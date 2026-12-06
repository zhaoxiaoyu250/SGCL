namespace ShiningGlowCraftLauncher.Models;

/// <summary>启动器全局配置（JSON 持久化）。</summary>
public class AppConfig
{
    public string GamePath { get; set; } = string.Empty;
    public string JavaPath { get; set; } = string.Empty;
    public int GlobalRamMb { get; set; } = 4096;

    /// <summary>下载源：official 或 bmclapi。</summary>
    public string DownloadSource { get; set; } = "official";

    /// <summary>下载并发线程数。</summary>
    public int MaxDownloadThreads { get; set; } = 64;

    /// <summary>主题色十六进制，如 #1772E2。</summary>
    public string ThemeColor { get; set; } = "#1772E2";

    /// <summary>最近一次使用的用户名（离线）。首次启动为空，由用户自己输入。</summary>
    public string LastUsername { get; set; } = string.Empty;

    /// <summary>是否已登录微软账号。</summary>
    public bool IsMicrosoftLoggedIn { get; set; }

    /// <summary>自定义模组保存目录；留空表示跟随游戏版本目录。</summary>
    public string ModsPath { get; set; } = string.Empty;

    /// <summary>额外 JVM 参数，如 -XX:+UseG1GC。</summary>
    public string JvmArguments { get; set; } = string.Empty;

    /// <summary>游戏窗口宽度。</summary>
    public int WindowWidth { get; set; } = 854;

    /// <summary>游戏窗口高度。</summary>
    public int WindowHeight { get; set; } = 480;

    /// <summary>是否以全屏启动。</summary>
    public bool FullScreen { get; set; }

    /// <summary>Modrinth 排序方式：relevance/downloads/follows/newest/updated。</summary>
    public string ModSort { get; set; } = "relevance";

    /// <summary>垃圾回收器：auto / g1 / zgc。</summary>
    public string GcMode { get; set; } = "auto";

    /// <summary>是否隔离所有版本（PCL 的“隔离所有版本”）。</summary>
    public bool IsolateAllVersions { get; set; }

    /// <summary>是否启用页面、胶囊与加载动画。</summary>
    public bool EnableAnimations { get; set; } = true;

    /// <summary>更新源，可填 http(s) 地址或本地 version.json 路径；默认读取已部署的官网。</summary>
    public string UpdateSource { get; set; } = "https://sgcl.pages.dev/version.json";
}
