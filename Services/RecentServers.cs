using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShiningGlowCraftLauncher.Services;

/// <summary>
/// 最近服务器游玩记录：写在 ConfigService.UserDataDir\recent_servers.json
/// （默认 %APPDATA%\SGCL，便携模式跟随程序目录），JSON 数组字段 name/ip/port/lastPlayed。
/// 直连启动成功后调用 Record；快速启动面板调用 Load 展示最多 10 条。
/// </summary>
public static class RecentServers
{
    public sealed class Entry
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("ip")] public string Ip { get; set; } = "";
        [JsonPropertyName("port")] public int Port { get; set; } = 25565;
        [JsonPropertyName("lastPlayed")] public DateTime LastPlayed { get; set; }

        /// <summary>展示与 QuickPlayMultiplayer 用的地址（默认端口省略）。</summary>
        [JsonIgnore]
        public string Address => Port == 25565 ? Ip : $"{Ip}:{Port}";
    }

    private const int MaxEntries = 10;
    private static readonly object Gate = new();

    private static string FilePath => Path.Combine(ConfigService.UserDataDir, "recent_servers.json");

    /// <summary>记录一次游玩：同 ip:port 只更新 lastPlayed（名称有新值时一并更新），按最近保留 10 条。失败静默，不影响启动流程。</summary>
    public static void Record(string name, string ip, int port)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(ip)) return;
            lock (Gate)
            {
                var list = LoadCore();
                var now = DateTime.Now;
                var hit = list.FirstOrDefault(s =>
                    string.Equals(s.Ip, ip, StringComparison.OrdinalIgnoreCase) && s.Port == port);
                if (hit != null)
                {
                    hit.LastPlayed = now;
                    if (!string.IsNullOrWhiteSpace(name)) hit.Name = name.Trim();
                }
                else
                {
                    list.Add(new Entry
                    {
                        Name = string.IsNullOrWhiteSpace(name) ? ip.Trim() : name.Trim(),
                        Ip = ip.Trim(),
                        Port = port,
                        LastPlayed = now
                    });
                }

                var trimmed = list.OrderByDescending(s => s.LastPlayed).Take(MaxEntries).ToList();
                Directory.CreateDirectory(ConfigService.UserDataDir);
                File.WriteAllText(FilePath,
                    JsonSerializer.Serialize(trimmed, new JsonSerializerOptions { WriteIndented = true }));
            }
        }
        catch { /* 记录失败不影响游戏启动 */ }
    }

    /// <summary>读取最近服务器：按 lastPlayed 降序，最多 10 条；文件缺失或损坏返回空列表。</summary>
    public static List<Entry> Load()
    {
        try
        {
            lock (Gate)
            {
                return LoadCore()
                    .Where(s => !string.IsNullOrWhiteSpace(s.Ip))
                    .OrderByDescending(s => s.LastPlayed)
                    .Take(MaxEntries)
                    .ToList();
            }
        }
        catch { return new List<Entry>(); }
    }

    private static List<Entry> LoadCore()
    {
        try
        {
            if (!File.Exists(FilePath)) return new List<Entry>();
            return JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(FilePath)) ?? new List<Entry>();
        }
        catch { return new List<Entry>(); }
    }
}
