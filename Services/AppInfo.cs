using System;
using System.Net.Http;

namespace ShiningGlowCraftLauncher;

/// <summary>全局版本信息，供设置页与更新检查使用。</summary>
public static class AppInfo
{
    public const string Version = "1.0.3";
    public const string DisplayVersion = "v" + Version;
    public const string ProductName = "SGCL";
    public const string FullName = "Shining Glow Craft Launcher";
    public const string Author = "曙光鸽鸽";

    /// <summary>随版本号自动更新的 User-Agent，所有 HTTP 请求统一使用，避免各处硬编码旧版本。</summary>
    public const string UserAgent = "SGCL/" + Version + " (" + FullName + ")";
    public const string UpdateUserAgent = "SGCL-Update/" + Version;

    /// <summary>流式下载统一缓冲区大小（80 KB），多处共用避免重复定义。</summary>
    public const int DownloadBufferSize = 81920;

    /// <summary>创建带统一 User-Agent 与超时的 HttpClient，避免各服务重复造客户端与 UA。</summary>
    public static HttpClient CreateHttpClient(TimeSpan timeout, string? userAgent = null)
    {
        var client = new HttpClient { Timeout = timeout };
        client.DefaultRequestHeaders.Add("User-Agent", userAgent ?? UserAgent);
        return client;
    }
}
