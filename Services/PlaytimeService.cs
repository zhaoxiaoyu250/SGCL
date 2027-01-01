using System.IO;
using System.Text.Json;

namespace ShiningGlowCraftLauncher.Services;

/// <summary>单个版本的游玩统计。</summary>
public sealed class PlaytimeRecord
{
    public string Version { get; set; } = "";
    public long Seconds { get; set; }
    public int Launches { get; set; }
    public DateTime LastPlayed { get; set; }
}

/// <summary>
/// 本地游玩时长统计：记录每个版本的累计时长与启动次数，仅存本地，不上传。
/// </summary>
public static class PlaytimeService
{
    private static readonly object Gate = new();
    private static string FilePath => Path.Combine(ConfigService.UserDataDir, "playtime.json");

    private static List<PlaytimeRecord> Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new List<PlaytimeRecord>();
            var json = File.ReadAllText(FilePath);
            return JsonSerializer.Deserialize<List<PlaytimeRecord>>(json) ?? new List<PlaytimeRecord>();
        }
        catch
        {
            // 解析失败（半截 JSON 等）：先把坏文件改名备份，避免随后的 Save 直接覆盖掉可恢复的历史
            try
            {
                var backup = FilePath + ".bad-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Move(FilePath, backup, true);
            }
            catch { /* 备份失败也不崩溃 */ }
            return new List<PlaytimeRecord>();
        }
    }

    private static void Save(List<PlaytimeRecord> list)
    {
        try
        {
            Directory.CreateDirectory(ConfigService.UserDataDir);
            // 与 ConfigService 一致：先写 .tmp 再原子替换，避免写入中途崩溃留下半截 JSON
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(list,
                new JsonSerializerOptions { WriteIndented = true }));
            try
            {
                File.Move(temp, FilePath, true);
            }
            catch
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                throw;
            }
        }
        catch { /* 统计写入失败不影响游戏启动 */ }
    }

    /// <summary>记录一次启动开始（启动次数 +1）。</summary>
    public static void RecordStart(string version)
    {
        if (string.IsNullOrWhiteSpace(version)) return;
        lock (Gate)
        {
            var list = Load();
            var rec = list.FirstOrDefault(r => r.Version == version);
            if (rec == null)
            {
                rec = new PlaytimeRecord { Version = version };
                list.Add(rec);
            }
            rec.Launches++;
            rec.LastPlayed = DateTime.Now;
            Save(list);
        }
    }

    /// <summary>记录一次游玩结束的时长。</summary>
    public static void RecordEnd(string version, TimeSpan duration)
    {
        if (string.IsNullOrWhiteSpace(version) || duration.TotalSeconds < 1) return;
        lock (Gate)
        {
            var list = Load();
            var rec = list.FirstOrDefault(r => r.Version == version);
            if (rec == null)
            {
                rec = new PlaytimeRecord { Version = version };
                list.Add(rec);
            }
            rec.Seconds += (long)duration.TotalSeconds;
            rec.LastPlayed = DateTime.Now;
            Save(list);
        }
    }

    /// <summary>返回全部游玩记录（按最近游玩倒序）；供主页仪表盘展示。</summary>
    public static List<PlaytimeRecord> GetAll()
    {
        lock (Gate)
        {
            return Load().OrderByDescending(r => r.LastPlayed).ToList();
        }
    }

    /// <summary>供界面展示的摘要，例如「累计 2 小时 15 分 · 启动 6 次」。</summary>
    public static string GetSummary(string version)
    {
        if (string.IsNullOrWhiteSpace(version)) return "";
        // 与 RecordStart/RecordEnd 共用同一把锁，避免读到写入中的半截数据
        lock (Gate)
        {
            var rec = Load().FirstOrDefault(r => r.Version == version);
            if (rec == null || rec.Launches == 0) return "尚无游玩记录";

            var span = TimeSpan.FromSeconds(rec.Seconds);
            var duration = span.TotalHours >= 1
                ? $"{(int)span.TotalHours} 小时 {span.Minutes} 分"
                : $"{span.Minutes} 分钟";
            return $"累计 {duration} · 启动 {rec.Launches} 次";
        }
    }
}
