using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ShiningGlowCraftLauncher.Services;

/// <summary>
/// 快速启动面板的世界条目：扫描 游戏目录\saves\ 下的世界文件夹，
/// 通过 SaveService 的最小 NBT 读取器（GZip + 大端二进制）解析 level.dat 的
/// Data.LevelName / Data.GameType / Data.LastPlayed，按最后游玩时间降序排列。
/// level.dat 缺失或解析失败时回退到文件夹名与文件夹 LastWriteTime，绝不抛异常。
/// </summary>
public sealed class WorldInfo
{
    /// <summary>saves 下的文件夹名：QuickPlaySingleplayer 需要用它（不是显示名）。</summary>
    public string FolderName { get; init; } = string.Empty;

    /// <summary>世界显示名：level.dat 的 LevelName，解析失败时为文件夹名。</summary>
    public string DisplayName { get; init; } = string.Empty;

    /// <summary>游戏模式：0 生存 / 1 创造 / 2 冒险 / 3 旁观。</summary>
    public int GameType { get; init; }

    /// <summary>最后游玩时间（本地时间）：LastPlayed 换算，失败时用文件夹修改时间兜底。</summary>
    public DateTime LastPlayed { get; init; }

    public string GameTypeText => GameType switch
    {
        1 => "创造",
        2 => "冒险",
        3 => "旁观",
        _ => "生存"
    };

    public string LastPlayedText => FormatRelative(LastPlayed);

    /// <summary>相对时间文案：今天 / 昨天 / N 天前 / 具体日期。</summary>
    public static string FormatRelative(DateTime time)
    {
        if (time == default) return "未知时间";
        var local = time.Kind == DateTimeKind.Utc ? time.ToLocalTime() : time;
        var days = (DateTime.Today - local.Date).Days;
        return days switch
        {
            <= 0 => "今天",
            1 => "昨天",
            < 7 => $"{days} 天前",
            _ => local.ToString("yyyy-MM-dd")
        };
    }

    /// <summary>扫描游戏目录下全部世界，按 LastPlayed 降序；任何单个世界出错都不影响其余条目。</summary>
    public static List<WorldInfo> ScanAll(string gamePath)
    {
        var result = new List<WorldInfo>();
        try
        {
            var saves = Path.Combine(gamePath ?? "", "saves");
            if (!Directory.Exists(saves)) return result;

            foreach (var dir in Directory.GetDirectories(saves))
            {
                try
                {
                    var folder = Path.GetFileName(dir);
                    if (string.IsNullOrEmpty(folder)) continue;
                    var info = SaveService.ReadWorldInfo(dir);
                    if (info == null)
                    {
                        // level.dat 缺失或损坏：用文件夹名 + 文件夹修改时间兜底
                        result.Add(new WorldInfo
                        {
                            FolderName = folder,
                            DisplayName = folder,
                            GameType = 0,
                            LastPlayed = SafeLastWrite(dir)
                        });
                        continue;
                    }

                    // LastPlayed 标准存的是毫秒；个别旧档/改版存秒，按数量级归一
                    var ms = info.LastPlayedMs;
                    if (ms > 0 && ms < 100_000_000_000L) ms *= 1000;
                    DateTime last;
                    try
                    {
                        last = ms > 0
                            ? DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime
                            : SafeLastWrite(dir);
                    }
                    catch { last = SafeLastWrite(dir); }

                    result.Add(new WorldInfo
                    {
                        FolderName = folder,
                        DisplayName = string.IsNullOrWhiteSpace(info.LevelName) ? folder : info.LevelName,
                        GameType = info.GameType,
                        LastPlayed = last
                    });
                }
                catch { /* 单个世界解析失败：跳过，不影响列表其余部分 */ }
            }
        }
        catch { /* saves 目录不可读：返回已收集到的部分（通常为空，界面显示空态） */ }

        return result
            .OrderByDescending(w => w.LastPlayed)
            .ThenBy(w => w.FolderName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static DateTime SafeLastWrite(string dir)
    {
        try { return Directory.GetLastWriteTime(dir); }
        catch { return default; }
    }
}
