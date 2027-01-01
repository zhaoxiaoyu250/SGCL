using System.Diagnostics;
using Microsoft.Win32;

namespace ShiningGlowCraftLauncher.Services;

/// <summary>检测桌面客户端的 URL 协议，并提供客户端优先、网页搜索回退。</summary>
public static class SocialLinkService
{
    public static bool IsClientInstalled(string platform) =>
        ProtocolsFor(platform).Any(IsProtocolRegistered);

    public static bool TryOpenClient(string platform, string keyword, out string protocol)
    {
        protocol = "";
        foreach (var candidate in ProtocolsFor(platform))
        {
            if (!IsProtocolRegistered(candidate)) continue;
            try
            {
                var uri = $"{candidate}://search?keyword={Uri.EscapeDataString(keyword)}";
                Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
                protocol = candidate;
                return true;
            }
            catch
            {
                // 协议注册失效时继续尝试其他客户端协议，最后由调用方回退网页。
            }
        }
        return false;
    }

    public static void OpenWebSearch(string platform, string keyword)
    {
        var key = Uri.EscapeDataString(keyword);
        var url = platform switch
        {
            "douyin" => $"https://www.douyin.com/search/{key}",
            "kuaishou" => $"https://www.kuaishou.com/search/video?searchKey={key}",
            "bilibili" => $"https://search.bilibili.com/all?keyword={key}",
            _ => throw new ArgumentOutOfRangeException(nameof(platform))
        };
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    // 缓存协议候选数组，避免每次查询都分配新数组
    private static readonly string[] DouyinProtocols = { "douyin", "snssdk1128" };
    private static readonly string[] KuaishouProtocols = { "kuaishou", "kwai", "gifshow" };
    private static readonly string[] BilibiliProtocols = { "bilibili" };

    private static IEnumerable<string> ProtocolsFor(string platform) => platform switch
    {
        "douyin" => DouyinProtocols,
        "kuaishou" => KuaishouProtocols,
        "bilibili" => BilibiliProtocols,
        _ => Array.Empty<string>()
    };

    // 注册表结果缓存带时间戳：客户端可能在运行期间安装/卸载，负缓存不能永久生效；
    // 超过 TTL 视为未缓存并重新检测
    private static readonly TimeSpan ProtocolCacheTtl = TimeSpan.FromMinutes(5);
    private static readonly Dictionary<string, (bool Registered, DateTime CheckedAt)> ProtocolCache = new(StringComparer.OrdinalIgnoreCase);

    private static bool IsProtocolRegistered(string protocol)
    {
        if (ProtocolCache.TryGetValue(protocol, out var cached) &&
            DateTime.UtcNow - cached.CheckedAt < ProtocolCacheTtl)
            return cached.Registered;
        bool result;
        try
        {
            using var key = Registry.ClassesRoot.OpenSubKey(protocol, false);
            if (key == null) { result = false; }
            else if (key.GetValue("URL Protocol") != null) { result = true; }
            else
            {
                using var command = key.OpenSubKey(@"shell\open\command", false);
                result = !string.IsNullOrWhiteSpace(command?.GetValue(null)?.ToString());
            }
        }
        catch
        {
            result = false;
        }
        ProtocolCache[protocol] = (result, DateTime.UtcNow);
        return result;
    }
}
