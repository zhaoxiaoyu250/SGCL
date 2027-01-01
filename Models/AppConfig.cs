namespace ShiningGlowCraftLauncher.Models;

/// <summary>启动器全局配置（JSON 持久化）。</summary>
public class AppConfig
{
    public string GamePath { get; set; } = string.Empty;
    public string JavaPath { get; set; } = string.Empty;
    public int GlobalRamMb { get; set; } = 4096;

    /// <summary>下载源：official 或 bmclapi。</summary>
    public string DownloadSource { get; set; } = "official";

    /// <summary>下载并发线程数（默认 8，避免对官方源过于激进触发限流）。</summary>
    public int MaxDownloadThreads { get; set; } = 8;

    /// <summary>是否启用 DoH 解析下载域名（默认开启；解析失败自动回退系统 DNS）。</summary>
    public bool EnableDoh { get; set; } = true;

    /// <summary>主题色十六进制，如 #1772E2。</summary>
    public string ThemeColor { get; set; } = "#1772E2";

    /// <summary>外观模式：system 跟随系统 / light 浅色 / dark 深色。</summary>
    public string ThemeMode { get; set; } = "dark";

    /// <summary>导航布局：true = 左侧边栏（默认），false = 顶部栏（旧样式）。</summary>
    public bool UseSideBar { get; set; } = true;

    /// <summary>侧边栏/顶栏自定义背景色（#RRGGBB）；空字符串表示跟随外观模式默认（浅色白 / 深色深灰）。</summary>
    public string SideBarColor { get; set; } = "";

    /// <summary>页面背景图：空字符串 = 无背景；builtin:bgN = 内置图；其余为本地图片绝对路径。</summary>
    public string PageBackground { get; set; } = "";

    /// <summary>已应用的皮肤：空字符串表示默认头像；builtin:xxx 表示内置皮肤；其余为自定义 PNG 路径。</summary>
    public string SelectedSkin { get; set; } = string.Empty;

    /// <summary>已应用的披风：空字符串表示不佩戴；builtin:xxx 表示内置披风；其余为自定义 PNG 路径。</summary>
    public string SelectedCape { get; set; } = string.Empty;

    /// <summary>最近一次使用的用户名（离线）。首次启动为空，由用户自己输入。</summary>
    public string LastUsername { get; set; } = string.Empty;

    /// <summary>已添加的游戏账号列表（离线 / 微软 / 第三方）。</summary>
    public List<AccountEntry> Accounts { get; set; } = new();

    /// <summary>当前使用的账号 Id；空字符串表示尚未登录任何账号。</summary>
    public string CurrentAccountId { get; set; } = string.Empty;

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

    /// <summary>是否允许从 minotar.net 拉取在线头像（会发送玩家名）。关闭后使用内置占位图。</summary>
    public bool UseOnlineAvatar { get; set; } = true;

    /// <summary>游戏成功启动后自动退出启动器，释放内存。</summary>
    public bool QuitAfterLaunch { get; set; }

    /// <summary>离线模式：不连接微软服务器，用离线用户名启动。</summary>
    public bool OfflineMode { get; set; }

    /// <summary>更新源：远程地址必须是 https；也可填本地 version.json 绝对路径。默认读取已部署的官网。</summary>
    public string UpdateSource { get; set; } = "https://sgcl.pages.dev/version.json";
}
