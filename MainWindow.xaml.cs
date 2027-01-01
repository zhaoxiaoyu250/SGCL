using System;
using System.Buffers;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using CmlLib.Core;
using CmlLib.Core.Auth;
using CmlLib.Core.Installers;
using ShiningGlowCraftLauncher.Dialogs;
using ShiningGlowCraftLauncher.Models;
using ShiningGlowCraftLauncher.Services;

namespace ShiningGlowCraftLauncher;

public partial class MainWindow : Window
{
    private readonly LaunchService _launchService = new();
    private MSession _session = MSession.CreateOfflineSession("Steve");
    private AppConfig _config = new();

    private Process? _gameProcess;

    /// <summary>游戏进程监控计时器（刷新运行时长与内存占用）。</summary>
    private readonly DispatcherTimer _gameMonitor = new() { Interval = TimeSpan.FromSeconds(2) };
    private string _currentSearchType = "vanilla";
    private string _currentSettingsTab = "launch";
    private string _currentVersionTab = "overview";
    private string _managingVersion = "";
    private string _currentVanillaFilter = "all";
    private readonly List<OnlineVersionItem> _allOnlineVersions = new();
    private readonly HashSet<string> _installedVersionsCache = new();
    /// <summary>可独立选择的版本（已排除仅作为 inheritsFrom 父版本存在的原版目录）。</summary>
    private readonly List<string> _selectableVersions = new();
    private VersionConfig _versionConfig = new();

    // Modrinth 分页状态
    private int _modOffset;
    private int _modTotalHits;
    private string _lastModQuery = "";
    private bool _modLoading;
    private bool _onlineLoading;
    private static bool _animationsEnabled = true;
    private const double SplashSwingMs = 320;
    private const double SplashFadeMs = 600;
    private const double SplashStartDelayMs = 1600;
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(10);
    private static readonly HttpClient DownloadHttp = AppInfo.CreateHttpClient(DownloadTimeout);

    private static readonly string[] ModpackOverrideDirs = { "overrides", "client-overrides" };
    private static readonly string[] SocialPlatforms = { "douyin", "kuaishou", "bilibili" };
    private static readonly string[] VersionSubTabs = { "resourcepack", "shader", "world", "server" };

    // 缓存进度条数组：SetBusy/SetProgress 触发频繁，避免每次都 new 数组造成 GC 压力
    private ProgressBar[]? _progressBars;
    private ProgressBar[] ProgressBars => _progressBars ??= new[] { ProgressBar, PbDownload };

    // 导航页与导航按钮固定，缓存避免每次快捷键都分配数组
    private FrameworkElement[]? _navPages;
    private FrameworkElement[] NavPages => _navPages ??= new[] { Page_Launch, Page_Download, Page_Multiplayer, Page_Friends, Page_Settings, Page_More };
    private Button[]? _navButtons;
    private Button[] NavButtons => _navButtons ??= new[] { BtnNavLaunch, BtnNavDownload, BtnNavMultiplayer, BtnNavFriends, BtnNavSettings, BtnNavMore };

    /// <summary>侧边栏布局生效时，屏幕上可见的导航按钮（账号管理页由头像进入，无独立按钮）。</summary>
    private Button[]? _sideNavButtons;
    private Button[] SideNavButtons => _sideNavButtons ??= new[] { BtnNavLaunch, BtnNavDownload, BtnNavMultiplayer, BtnNavFriends, BtnNavSettings, BtnNavMore };

    /// <summary>侧边栏布局是否生效（设置 → 个性化可切换回顶部栏）。</summary>
    private bool IsSideBarLayout => SideNavBar != null && SideNavBar.Visibility == Visibility.Visible;

    /// <summary>已知的 Mojang 愚人节版本 id（官方清单里标为 snapshot，只能靠名单区分）。</summary>
    private static readonly HashSet<string> AprilFoolsVersions = new(StringComparer.OrdinalIgnoreCase)
    {
        "2.0", "15w14a", "1.RV-Pre1", "3D Shareware v1.34", "20w14infinite",
        "22w13oneblockatatime", "23w13a_or_b", "24w14potato", "25w14craftmine"
    };

    public MainWindow()
    {
        InitializeComponent();
        // 记录 XAML 中初始可见的页面，避免首次点击当前页时重复触发切换动画
        _currentPage = FindVisiblePage();

        // 全局按钮动效（悬停上浮 / 按下回弹 / 点击脉冲）
        WireButtonAnimations();

        // 游戏进程监控：运行中每 2 秒刷新耗时与内存占用
        _gameMonitor.Tick += (_, _) => UpdateGameMonitor();
        _gameMonitor.Start();

        // 列表项生成后逐项淡入（错峰），让数据加载更有层次
        LstOnlineVersions.ItemContainerGenerator.StatusChanged += (_, _) => AnimateGeneratedItems(LstOnlineVersions);
        LstModrinthResults.ItemContainerGenerator.StatusChanged += (_, _) => AnimateGeneratedItems(LstModrinthResults);

        // 关键：先检测内存设定 Slider 上限，再加载配置写入 Value，
        // 避免存档内存超过默认 Maximum 时抛 ArgumentOutOfRangeException。
        DetectSystemMemory();
        LoadGlobalConfig();
        EnsureAccountsMigrated();
        ApplySessionToUI();
        NormalizeSelectedAssets();
        ApplyNavigationLayout();

        PlaySplashAnimation();

        SourceInitialized += MainWindow_SourceInitialized;

        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
        // 列表滚动减速：默认一档滚轮滚 3 行，过快，这里统一压到约 1 行
        PreviewMouseWheel += Window_PreviewMouseWheelSlow;

        // 窗口尺寸变化后重新对齐导航胶囊，避免位置漂移
        SizeChanged += (_, _) => ResyncNavPill();
        // 进度事件只订阅这一次（LaunchService 内部也只订阅 CmlLib 一次），彻底避免重复刷屏
        _launchService.FileProgressChanged += LaunchService_FileProgressChanged;
        // 官方源失败自动回退镜像时给用户提示
        _launchService.MirrorFallbackActivated += (_, _) => Dispatcher.Invoke(() =>
            SetStatus("官方下载源不可用，已自动切换到 BMCLAPI 镜像"));
    }

    // ===================== 初始化与动画 =====================

    private void PlaySplashAnimation()
    {
        if (!_animationsEnabled)
        {
            SplashOverlay.Visibility = Visibility.Collapsed;
            _ = RefreshLocalVersionsAsync();
            _ = LoadOnlineVersionsAsync();
            return;
        }

        // 简单可靠：3秒后直接隐藏开屏，不做复杂动画（避免遮罩卡住）
        var timer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(3)
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            SplashOverlay.Visibility = Visibility.Collapsed;
            _ = RefreshLocalVersionsAsync();
            _ = LoadOnlineVersionsAsync();
            PlayDashboardEnterAnimation();
        };
        timer.Start();
    }

    // ===================== 全局按钮动效（一次注册覆盖所有按钮） =====================

    private void WireButtonAnimations()
    {
        AddHandler(Button.MouseEnterEvent, new MouseEventHandler(OnAnyButtonEnter), true);
        AddHandler(Button.MouseLeaveEvent, new MouseEventHandler(OnAnyButtonLeave), true);
        AddHandler(Button.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnAnyButtonDown), true);
        AddHandler(Button.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(OnAnyButtonUp), true);
    }

    private static Button? FindAncestorButton(DependencyObject? node)
    {
        var depth = 0;
        while (node is not null && depth++ < 24)
        {
            if (node is Button b) return b;
            node = node is Visual v ? VisualTreeHelper.GetParent(v) : LogicalTreeHelper.GetParent(node);
        }
        return null;
    }

    private static bool IsDashLink(Button b) =>
        b.Tag is string tag && tag.StartsWith("dash:", StringComparison.Ordinal);

    /// <summary>取快捷入口模板里的箭头元素，用于悬停时轻推。</summary>
    private static void NudgeDashArrow(Button b, double toX, double ms)
    {
        if (b.Template is null) b.ApplyTemplate();
        if (b.Template?.FindName("arrow", b) is FrameworkElement arrow)
            UiAnimations.NudgeX(arrow, toX, ms);
    }

    private void OnAnyButtonEnter(object sender, MouseEventArgs e)
    {
        var b = FindAncestorButton(e.OriginalSource as DependencyObject);
        if (b is null || !b.IsEnabled) return;
        if (IsDashLink(b)) { NudgeDashArrow(b, 4, 150); return; }
        UiAnimations.HoverLift(b);
    }

    private void OnAnyButtonLeave(object sender, MouseEventArgs e)
    {
        var b = FindAncestorButton(e.OriginalSource as DependencyObject);
        if (b is null || b.IsMouseOver) return; // 鼠标仍在按钮内部（仅在子元素间移动）时不复位，避免抖动
        if (IsDashLink(b)) { NudgeDashArrow(b, 0, 180); return; }
        UiAnimations.HoverReset(b);
    }

    private void OnAnyButtonDown(object sender, MouseButtonEventArgs e)
    {
        var b = FindAncestorButton(e.OriginalSource as DependencyObject);
        if (b is null || !b.IsEnabled || IsDashLink(b)) return;
        UiAnimations.PressDown(b);
    }

    private void OnAnyButtonUp(object sender, MouseButtonEventArgs e)
    {
        var b = FindAncestorButton(e.OriginalSource as DependencyObject);
        if (b is null || !b.IsEnabled || IsDashLink(b)) return;
        UiAnimations.PressRelease(b);
        UiAnimations.RippleScale(b);
    }

    /// <summary>列表容器生成完成后，对前若干项做错峰淡入。</summary>
    private void AnimateGeneratedItems(ItemsControl list)
    {
        if (!_animationsEnabled) return;
        if (list.ItemContainerGenerator.Status
            != System.Windows.Controls.Primitives.GeneratorStatus.ContainersGenerated) return;

        var items = new List<FrameworkElement>();
        for (var i = 0; i < list.Items.Count && i < 16; i++)
            if (list.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement fe)
                items.Add(fe);

        if (items.Count > 0)
            UiAnimations.StaggerFadeIn(items, 220, 35);
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        // DetectSystemMemory 已在构造函数中执行（用于先设定 Slider 上限再加载配置），此处无需重复
        ThemeService.ApplyFromConfig(_config);
        ThemeService.Applied += OnThemeApplied;
        UpdateThemeModeHint();
        BuildBackgroundThumbs();
        UpdateSideBarColorSelection();
        ApplyPageBackground();
        InitBubbleHints();

        // 内容区入场动画
        UiAnimations.ContentEnter(MainContentArea);

        // 不铺满屏幕：把窗口限制在工作区内，并确保不是最大化状态
        WindowState = WindowState.Normal;
        var workArea = SystemParameters.WorkArea;
        if (Width > workArea.Width * 0.92)
            Width = Math.Max(MinWidth, workArea.Width * 0.9);
        if (Height > workArea.Height * 0.9)
            Height = Math.Max(MinHeight, workArea.Height * 0.86);

        // 布局完成后对齐导航选中态（侧边栏高亮 / 顶部胶囊），避免初始状态错位
        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            HighlightNavButton(BtnNavLaunch);
            SyncVanillaFilterPill(false);
        }), System.Windows.Threading.DispatcherPriority.Loaded);

        // 微软账号的静默续期已并入 EnsureAccountsMigrated()（构造函数内按当前账号类型触发），此处不再重复请求

        // 命令行指定的版本：选中并直接启动，方便快捷方式/第三方工具调用
        var cliVersion = App.StartupLaunchVersion;
        if (!string.IsNullOrWhiteSpace(cliVersion))
        {
            var match = CmbLocalVersions.Items.Cast<object>()
                .Select(o => o?.ToString())
                .FirstOrDefault(v => string.Equals(v, cliVersion, StringComparison.OrdinalIgnoreCase));
            if (match != null)
            {
                CmbLocalVersions.SelectedItem = match;
                SetStatus($"命令行启动：{match}");
                await Task.Delay(600);
                BtnLaunch_Click(BtnLaunch, new RoutedEventArgs());
            }
            else
            {
                ThemedMsg.Show($"命令行指定的版本「{cliVersion}」未安装。", "未找到版本",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    private void DetectSystemMemory()
    {
        var (totalMb, maxAllowedMb) = MemoryDetector.Detect();
        // 检测失败时 maxAllowedMb 仍带兜底上限，滑块上限同样应用
        if (maxAllowedMb > 0)
        {
            SliderGlobalRam.Maximum = maxAllowedMb;
            SliderVSettingsRam.Maximum = maxAllowedMb;
        }
        TxtGlobalMemoryInfo.Text = totalMb > 0
            ? $"系统总内存：{totalMb} MB　|　建议上限：{maxAllowedMb} MB"
            : $"无法检测系统内存，使用兜底上限 {maxAllowedMb} MB";
    }

    // ===================== 配置 =====================

    private void LoadGlobalConfig()
    {
        _config = ConfigService.LoadGlobal();

        TxtGlobalGamePath.Text = _config.GamePath;
        TxtGlobalJavaPath.Text = _config.JavaPath;
        TxtModsPath.Text = _config.ModsPath;
        TxtJvmArgs.Text = _config.JvmArguments;
        TxtWindowWidth.Text = _config.WindowWidth.ToString();
        TxtWindowHeight.Text = _config.WindowHeight.ToString();
        ChkFullScreen.IsChecked = _config.FullScreen;
        CmbGcMode.SelectedIndex = _config.GcMode switch { "g1" => 1, "zgc" => 2, _ => 0 };
        CmbGlobalIsolation.SelectedIndex = _config.IsolateAllVersions ? 1 : 0;
        SliderGlobalRam.Value = Math.Min(_config.GlobalRamMb, (int)SliderGlobalRam.Maximum);
        SliderThreads.Value = _config.MaxDownloadThreads;
        TxtThreadsValue.Text = ((int)SliderThreads.Value).ToString();
        CmbDownloadSource.SelectedIndex = _config.DownloadSource == "bmclapi" ? 1 : 0;
        ChkEnableDoh.IsChecked = _config.EnableDoh;
        AppInfo.DohEnabled = _config.EnableDoh;
        ChkEnableAnimations.IsChecked = _config.EnableAnimations;
        ChkUseOnlineAvatar.IsChecked = _config.UseOnlineAvatar;
        ChkUseSideBar.IsChecked = _config.UseSideBar;
        ChkQuitAfterLaunch.IsChecked = _config.QuitAfterLaunch;
        ChkOfflineMode.IsChecked = _config.OfflineMode;
        _animationsEnabled = _config.EnableAnimations;
        Controls.PickaxeLoader.AnimationsEnabled = _animationsEnabled;
        UiAnimations.Enabled = _animationsEnabled;

        // 版本号与更新源
        TxtCurrentVersion.Text = AppInfo.DisplayVersion;
        TxtAboutVersion.Text = "版本 " + AppInfo.DisplayVersion;
        TxtUpdateSource.Text = _config.UpdateSource;

        _launchService.Configure(_config.GamePath, _config.DownloadSource, _config.MaxDownloadThreads);
        ThemeService.ApplyFromConfig(_config);
        UpdateThemeModeSelection(_config.ThemeMode);

        // 恢复上次的 Modrinth 排序
        foreach (var item in CmbModSort.Items.OfType<ComboBoxItem>())
        {
            if ((item.Tag?.ToString() ?? "") == _config.ModSort)
            {
                CmbModSort.SelectedItem = item;
                break;
            }
        }
        if (CmbModSort.SelectedIndex < 0) CmbModSort.SelectedIndex = 0;

        if (!string.IsNullOrWhiteSpace(_config.LastUsername) && _session.Username != _config.LastUsername)
        {
            _session = MSession.CreateOfflineSession(_config.LastUsername);
            ApplySessionToUI();
        }
    }

    private void SaveGlobalConfig()
    {
        _config.GamePath = TxtGlobalGamePath.Text.Trim();
        _config.JavaPath = TxtGlobalJavaPath.Text.Trim();
        _config.ModsPath = TxtModsPath.Text.Trim();
        _config.JvmArguments = TxtJvmArgs.Text.Trim();
        _config.WindowWidth = int.TryParse(TxtWindowWidth.Text.Trim(), out var w) && w >= 320 ? w : 854;
        _config.WindowHeight = int.TryParse(TxtWindowHeight.Text.Trim(), out var h) && h >= 240 ? h : 480;
        _config.FullScreen = ChkFullScreen.IsChecked == true;
        _config.GcMode = (CmbGcMode.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "auto";
        _config.IsolateAllVersions = (CmbGlobalIsolation.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "all";
        _config.GlobalRamMb = (int)SliderGlobalRam.Value;
        _config.MaxDownloadThreads = (int)SliderThreads.Value;
        _config.DownloadSource = (CmbDownloadSource.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "official";
        _config.EnableDoh = ChkEnableDoh.IsChecked == true;
        AppInfo.DohEnabled = _config.EnableDoh;
        _config.ModSort = (CmbModSort.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "relevance";
        _config.EnableAnimations = ChkEnableAnimations.IsChecked == true;
        _config.UseOnlineAvatar = ChkUseOnlineAvatar.IsChecked == true;
        _config.UseSideBar = ChkUseSideBar.IsChecked == true;
        _config.QuitAfterLaunch = ChkQuitAfterLaunch.IsChecked == true;
        _config.OfflineMode = ChkOfflineMode.IsChecked == true;
        _animationsEnabled = _config.EnableAnimations;
        Controls.PickaxeLoader.AnimationsEnabled = _animationsEnabled;
        UiAnimations.Enabled = _animationsEnabled;
        // LastUsername 跟随当前账号，避免把默认会话名（Steve）写回配置造成“假登录”
        _config.LastUsername = CurrentAccount()?.Name ?? _config.LastUsername;
        ConfigService.SaveGlobal(_config);
        _launchService.Configure(_config.GamePath, _config.DownloadSource, _config.MaxDownloadThreads);
    }

    /// <summary>局部开关专用：只持久化内存中已更新的字段，不回读任何控件，避免把半截输入写进全局配置。</summary>
    private void SaveConfigOnly() => ConfigService.SaveGlobal(_config);

    // ===================== 账号管理 =====================

    /// <summary>内置头像候选（取对应皮肤贴图的正脸），与皮肤页共用 /Assets/skins 资源。</summary>
    private static readonly (string Id, string Name)[] BuiltinAvatars =
    {
        ("steve", "史蒂夫"), ("alex", "艾莉克斯"), ("mojang", "Mojang"),
        ("notch", "Notch"), ("creeper", "苦力怕"), ("herobrine", "Herobrine")
    };

    /// <summary>账号类型显示名（离线 / 微软 / 第三方）。</summary>
    private static string AccountTypeDisplay(string type) => type switch
    {
        "microsoft" => "微软账号",
        "thirdparty" => "第三方账号",
        _ => "离线账号"
    };

    /// <summary>当前账号条目；未添加任何账号时返回 null。</summary>
    private AccountEntry? CurrentAccount() =>
        _config.Accounts.FirstOrDefault(a => a.Id == _config.CurrentAccountId);

    /// <summary>
    /// 把旧版「单一用户名」迁移成账号列表，并保证 CurrentAccountId 指向真实存在的账号。
    /// 既无账号也无用户名时保持未登录状态，由主页引导用户去账号页添加。
    /// </summary>
    private void EnsureAccountsMigrated()
    {
        var changed = false;
        _config.Accounts ??= new();

        // 旧配置只有一个 LastUsername：迁移成一个离线账号
        if (_config.Accounts.Count == 0 && !string.IsNullOrWhiteSpace(_config.LastUsername))
        {
            var legacy = new AccountEntry { Type = "offline", Name = _config.LastUsername.Trim() };
            _config.Accounts.Add(legacy);
            _config.CurrentAccountId = legacy.Id;
            changed = true;
        }

        // 当前账号丢失（配置损坏 / 手工删条目）时回落到列表第一个
        if (_config.Accounts.Count > 0 && CurrentAccount() is null)
        {
            _config.CurrentAccountId = _config.Accounts[0].Id;
            changed = true;
        }
        if (_config.Accounts.Count == 0 && !string.IsNullOrEmpty(_config.CurrentAccountId))
        {
            _config.CurrentAccountId = string.Empty;
            changed = true;
        }

        var current = CurrentAccount();
        if (current is not null) _config.IsMicrosoftLoggedIn = current.Type == "microsoft";
        if (changed) ConfigService.SaveGlobal(_config);
        if (current is null) return;

        if (current.Type == "microsoft")
        {
            // 微软账号：用本地缓存令牌静默续期，失败回退离线身份并在状态栏提示
            _ = RestoreMicrosoftSessionAsync(current);
        }
        else
        {
            // 离线与第三方都以离线会话进入（第三方以离线 UUID 方式进服）
            _session = MSession.CreateOfflineSession(current.Name);
        }
    }

    /// <summary>启动时对微软账号做静默登录；失败则临时用同名离线身份显示。</summary>
    private async Task RestoreMicrosoftSessionAsync(AccountEntry acc)
    {
        var needRelogin = false;
        try
        {
            var s = await _launchService.TrySilentMicrosoftLoginAsync();
            if (s != null)
            {
                _session = s;
                // 静默登录带回的是真实档案名，顺手纠正本地记录
                if (!string.IsNullOrWhiteSpace(s.Username) && s.Username != acc.Name)
                {
                    acc.Name = s.Username!;
                    _config.LastUsername = acc.Name;
                    ConfigService.SaveGlobal(_config);
                }
            }
            else needRelogin = true;
        }
        catch { needRelogin = true; }

        if (needRelogin) _session = MSession.CreateOfflineSession(acc.Name);
        await Dispatcher.InvokeAsync(new Action(() =>
        {
            ApplySessionToUI();
            if (needRelogin) SetStatus("微软账号需要重新登录");
        }));
    }

    /// <summary>切换当前账号：微软账号尝试静默续期，其余直接按离线身份进入。</summary>
    private async void SwitchAccount(AccountEntry acc)
    {
        _config.CurrentAccountId = acc.Id;
        _config.LastUsername = acc.Name;
        _config.IsMicrosoftLoggedIn = acc.Type == "microsoft";
        ConfigService.SaveGlobal(_config);

        var needRelogin = false;
        if (acc.Type == "microsoft")
        {
            SetBusy(true);
            try
            {
                var s = await _launchService.TrySilentMicrosoftLoginAsync();
                if (s != null)
                {
                    _session = s;
                    if (!string.IsNullOrWhiteSpace(s.Username) && s.Username != acc.Name)
                    {
                        acc.Name = s.Username!;
                        _config.LastUsername = acc.Name;
                    }
                }
                else needRelogin = true;
            }
            catch { needRelogin = true; }
            finally { SetBusy(false); }
            if (needRelogin) _session = MSession.CreateOfflineSession(acc.Name);
        }
        else
        {
            _session = MSession.CreateOfflineSession(acc.Name);
        }

        ConfigService.SaveGlobal(_config);
        ApplySessionToUI();
        SetStatus(needRelogin
            ? $"已切换到账号 {acc.Name}，但微软账号需要重新登录"
            : $"已切换到账号 {acc.Name}");
    }

    /// <summary>删除账号；删掉的是当前账号时自动切到剩余第一个，全部删空则回到未登录状态。</summary>
    private void RemoveAccount(AccountEntry acc)
    {
        var wasCurrent = acc.Id == _config.CurrentAccountId;
        _config.Accounts.Remove(acc);
        // 同步注销好友服务的身份（异步、失败忽略）
        UnregisterFriendIdentity(acc);

        if (wasCurrent)
        {
            var next = _config.Accounts.FirstOrDefault();
            if (next != null)
            {
                _config.CurrentAccountId = next.Id;
                _config.LastUsername = next.Name;
                _session = MSession.CreateOfflineSession(next.Name);
            }
            else
            {
                _config.CurrentAccountId = string.Empty;
                _config.LastUsername = string.Empty;
                _session = MSession.CreateOfflineSession("Steve");
            }
        }
        _config.IsMicrosoftLoggedIn = CurrentAccount()?.Type == "microsoft";
        ConfigService.SaveGlobal(_config);
        ApplySessionToUI();
        SetStatus($"已删除账号 {acc.Name}");
    }

    /// <summary>校验昵称：非空、不含空格、最长 16 字符、同类型内不重名。</summary>
    private bool ValidateAccountName(string name, string type, AccountEntry? self)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            ThemedMsg.Show(this, "请输入有效的玩家昵称。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }
        if (name.Length > 16 || name.Any(char.IsWhiteSpace))
        {
            ThemedMsg.Show(this, "昵称不能包含空格，且最长 16 个字符。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }
        if (_config.Accounts.Any(a => !ReferenceEquals(a, self) && a.Type == type &&
                string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            ThemedMsg.Show(this, $"已存在同名的{AccountTypeDisplay(type)}。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }
        return true;
    }

    /// <summary>重命名账号（微软账号名由游戏档案决定，不允许改）。</summary>
    private void RenameAccount(AccountEntry acc)
    {
        if (acc.Type == "microsoft")
        {
            ThemedMsg.Show(this, "微软账号的玩家名由游戏档案决定，无法在此修改。", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var input = InputDialog.Show(this, "修改昵称", "输入新的玩家昵称（最长 16 个字符）：", acc.Name);
        if (input == null) return;
        var name = input.Trim();
        if (!ValidateAccountName(name, acc.Type, acc)) return;

        acc.Name = name;
        if (acc.Id == _config.CurrentAccountId)
        {
            _config.LastUsername = name;
            _session = MSession.CreateOfflineSession(name);
        }
        ConfigService.SaveGlobal(_config);
        ApplySessionToUI();
        SetStatus($"昵称已修改为：{name}");
    }

    /// <summary>把头像写到当前账号（builtin:xxx 或本地图片绝对路径；空串表示跟随在线头像）。</summary>
    private void SetCurrentAccountAvatar(string value)
    {
        var acc = CurrentAccount();
        if (acc is null)
        {
            SetStatus("请先添加一个账号");
            return;
        }
        acc.Avatar = value ?? string.Empty;
        ConfigService.SaveGlobal(_config);
        ApplySessionToUI();
        SetStatus(string.IsNullOrEmpty(acc.Avatar) ? "已改用在线头像" : "账号头像已更新");
    }

    /// <summary>
    /// 按账号 Avatar 取头像位图：builtin:xxx 取皮肤正脸，其余按本地图片读取；
    /// 返回 null 表示该账号没有自定义头像，需要走在线 / 缓存加载。
    /// </summary>
    private ImageSource? AccountAvatarImage(AccountEntry acc)
    {
        if (string.IsNullOrWhiteSpace(acc.Avatar)) return null;
        if (acc.Avatar.StartsWith(BuiltinPrefix, StringComparison.Ordinal)) return CropFace(LoadSkinAsset(acc.Avatar));
        return File.Exists(acc.Avatar) ? LoadBitmapSafe(acc.Avatar, true) : null;
    }

    // ===================== 账号管理页 UI =====================

    /// <summary>重建「已添加账号」卡片列表。</summary>
    private void BuildAccountList()
    {
        if (AccountListHost is null) return;
        AccountListHost.Children.Clear();
        if (TxtNoAccounts != null)
            TxtNoAccounts.Visibility = _config.Accounts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var current = CurrentAccount();
        foreach (var acc in _config.Accounts)
            AccountListHost.Children.Add(CreateAccountRow(acc, ReferenceEquals(acc, current)));
    }

    /// <summary>单行账号条目：头像 + 昵称 + 类型标签（当前账号加「使用中」徽标）+ 操作按钮。</summary>
    private FrameworkElement CreateAccountRow(AccountEntry acc, bool isCurrent)
    {
        var row = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 8),
            BorderThickness = new Thickness(isCurrent ? 2 : 1)
        };
        row.SetResourceReference(Border.BackgroundProperty, "LightBgColor");
        row.SetResourceReference(Border.BorderBrushProperty, isCurrent ? "AccentText" : "BorderColor");

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // 头像：40×40，内置头像取皮肤正脸，未设置时用在线 / 缓存头像
        var avatarHost = new Border
        {
            Width = 40,
            Height = 40,
            CornerRadius = new CornerRadius(8),
            ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center
        };
        avatarHost.SetResourceReference(Border.BackgroundProperty, "AccentLight");
        var avatarImage = new Image
        {
            Width = 40,
            Height = 40,
            Stretch = Stretch.UniformToFill,
            Source = AccountAvatarImage(acc) ?? TryLoadCachedAvatar(acc.Name) ?? DefaultAvatar
        };
        RenderOptions.SetBitmapScalingMode(avatarImage, BitmapScalingMode.NearestNeighbor);
        avatarHost.Child = avatarImage;
        grid.Children.Add(avatarHost);

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        var nameBlock = new TextBlock
        {
            Text = acc.Name,
            FontSize = 15,
            FontWeight = FontWeights.Bold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 300
        };
        nameBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        info.Children.Add(nameBlock);

        var tags = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 5, 0, 0) };
        tags.Children.Add(CreateTag(acc.Type == "thirdparty" && !string.IsNullOrWhiteSpace(acc.AuthServer)
            ? $"{AccountTypeDisplay(acc.Type)} · {acc.AuthServer}"
            : AccountTypeDisplay(acc.Type), "AccentLight", "AccentText"));
        if (isCurrent) tags.Children.Add(CreateTag("使用中", "AccentLight", "AccentText", true));
        info.Children.Add(tags);
        Grid.SetColumn(info, 1);
        grid.Children.Add(info);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(actions, 2);
        if (!isCurrent) actions.Children.Add(CreateChipButton("切换", "AccentText", "ControlBorderColor", () => SwitchAccount(acc)));
        if (acc.Type != "microsoft") actions.Children.Add(CreateChipButton("修改昵称", null, "ControlBorderColor", () => RenameAccount(acc)));
        actions.Children.Add(CreateSolidChipButton("删除", "DangerBgColor", () =>
        {
            var r = ThemedMsg.Show(this, $"确定删除账号「{acc.Name}」吗？删除后需要重新添加。",
                "确认删除", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r == MessageBoxResult.Yes) RemoveAccount(acc);
        }));
        if (actions.Children.Count == 0) actions.Children.Add(CreateChipButton("当前", null, "ControlBorderColor", () => { }));
        grid.Children.Add(actions);

        row.Child = grid;
        return row;
    }

    /// <summary>实心强调版操作按钮（删除用：红底白字，一眼可见）。</summary>
    private Button CreateSolidChipButton(string text, string backgroundKey, Action onClick)
    {
        var button = new Button
        {
            Content = text,
            Height = 30,
            Padding = new Thickness(14, 0, 14, 0),
            FontSize = 12.5,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(8, 0, 0, 0),
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            Focusable = false,
            Foreground = System.Windows.Media.Brushes.White
        };
        button.SetResourceReference(Control.BackgroundProperty, backgroundKey);
        button.Click += (_, _) => onClick();
        return button;
    }

    /// <summary>圆角小标签（类型 / 使用中徽标）。</summary>
    private static Border CreateTag(string text, string backgroundKey, string foregroundKey, bool bold = false)
    {
        var tag = new Border
        {
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(0, 0, 8, 0)
        };
        tag.SetResourceReference(Border.BackgroundProperty, backgroundKey);
        var label = new TextBlock { Text = text, FontSize = 11, FontWeight = bold ? FontWeights.Bold : FontWeights.Normal };
        label.SetResourceReference(TextBlock.ForegroundProperty, foregroundKey);
        tag.Child = label;
        return tag;
    }

    /// <summary>账号行右侧的小按钮：统一描边样式，颜色全部走主题资源。</summary>
    private Button CreateChipButton(string text, string? foregroundKey, string borderKey, Action onClick)
    {
        var button = new Button
        {
            Content = text,
            Height = 30,
            Padding = new Thickness(12, 0, 12, 0),
            FontSize = 12.5,
            Margin = new Thickness(8, 0, 0, 0),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Focusable = false
        };
        button.SetResourceReference(Control.BackgroundProperty, "CardBgColor");
        button.SetResourceReference(Control.BorderBrushProperty, borderKey);
        button.SetResourceReference(Control.ForegroundProperty, foregroundKey ?? "TextSecondary");
        button.Click += (_, _) => onClick();
        return button;
    }

    /// <summary>重建主页「切换」弹层里的账号列表（不提供添加入口）。</summary>
    private void BuildSwitchList()
    {
        if (SwitchListHost is null) return;
        SwitchListHost.Children.Clear();

        if (_config.Accounts.Count == 0)
        {
            var empty = new TextBlock { Text = "还没有账号", FontSize = 12.5, Margin = new Thickness(8, 4, 8, 6) };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedColor");
            SwitchListHost.Children.Add(empty);
            return;
        }

        var current = CurrentAccount();
        foreach (var acc in _config.Accounts)
        {
            var isCurrent = ReferenceEquals(acc, current);
            var item = new Button
            {
                Height = 40,
                Padding = new Thickness(8, 0, 8, 0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = System.Windows.Media.Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Focusable = false,
                Margin = new Thickness(0, 1, 0, 1)
            };

            var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var mini = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(5),
                ClipToBounds = true,
                VerticalAlignment = VerticalAlignment.Center
            };
            mini.SetResourceReference(Border.BackgroundProperty, "AccentLight");
            var miniImage = new Image
            {
                Width = 24,
                Height = 24,
                Stretch = Stretch.UniformToFill,
                Source = AccountAvatarImage(acc) ?? TryLoadCachedAvatar(acc.Name) ?? DefaultAvatar
            };
            RenderOptions.SetBitmapScalingMode(miniImage, BitmapScalingMode.NearestNeighbor);
            mini.Child = miniImage;
            panel.Children.Add(mini);

            var label = new TextBlock
            {
                Text = acc.Name,
                FontSize = 13.5,
                FontWeight = isCurrent ? FontWeights.Bold : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 150
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, isCurrent ? "AccentText" : "TextPrimary");
            panel.Children.Add(label);
            if (isCurrent) panel.Children.Add(CreateTag("使用中", "AccentLight", "AccentText", true));

            item.Content = panel;
            item.Click += (_, _) =>
            {
                if (PopupAccountSwitch != null) PopupAccountSwitch.IsOpen = false;
                if (!isCurrent) SwitchAccount(acc);
            };
            SwitchListHost.Children.Add(item);
        }
    }

    /// <summary>重建内置头像选择区，选中态对应当前账号的 Avatar 字段。</summary>
    private void BuildBuiltinAvatarList()
    {
        if (BuiltinAvatarHost is null) return;
        BuiltinAvatarHost.Children.Clear();
        var current = CurrentAccount();

        foreach (var (id, name) in BuiltinAvatars)
        {
            var value = BuiltinPrefix + id;
            var selected = current?.Avatar == value;
            var button = new Button
            {
                Width = 44,
                Height = 44,
                Margin = new Thickness(0, 0, 10, 10),
                Padding = new Thickness(2),
                BorderThickness = new Thickness(selected ? 2 : 1),
                Cursor = Cursors.Hand,
                Focusable = false,
                ToolTip = $"{name} · 设为当前账号头像"
            };
            button.SetResourceReference(Control.BackgroundProperty, "LightBgColor");
            button.SetResourceReference(Control.BorderBrushProperty, selected ? "AccentText" : "BorderColor");

            var host = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(6),
                ClipToBounds = true,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            host.SetResourceReference(Border.BackgroundProperty, "AccentLight");
            var image = new Image
            {
                Width = 34,
                Height = 34,
                Stretch = Stretch.UniformToFill,
                Source = CropFace(LoadSkinAsset(value)) ?? DefaultAvatar
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
            host.Child = image;
            button.Content = host;

            var captured = value;
            button.Click += (_, _) => SetCurrentAccountAvatar(captured);
            BuiltinAvatarHost.Children.Add(button);
        }
    }

    // ===================== 账号页事件 =====================

    private void BtnBackToLaunch_Click(object sender, RoutedEventArgs e) => ShowPage(Page_Launch);

    /// <summary>添加离线账号：输入昵称后立即切换为当前账号。</summary>
    private void BtnAddOffline_Click(object sender, RoutedEventArgs e)
    {
        var input = InputDialog.Show(this, "添加离线账号", "输入玩家昵称（最长 16 个字符）：", "");
        if (input == null) return;
        var name = input.Trim();
        if (!ValidateAccountName(name, "offline", null)) return;

        var acc = new AccountEntry { Type = "offline", Name = name };
        _config.Accounts.Add(acc);
        SwitchAccount(acc);
        SetStatus($"已添加离线账号 {name}");
    }

    /// <summary>添加微软账号：走与设置页相同的登录流程，成功后替换本机唯一的微软账号条目。</summary>
    private async void BtnAddMicrosoft_Click(object sender, RoutedEventArgs e)
    {
        var ok = await DoMicrosoftLoginAsync();
        if (ok) SetStatus($"已添加微软账号 {CurrentAccount()?.Name}");
    }

    /// <summary>展开 / 收起第三方账号内联表单。</summary>
    private void BtnAddThirdParty_Click(object sender, RoutedEventArgs e)
    {
        var open = PanelThirdParty.Visibility != Visibility.Visible;
        PanelThirdParty.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (open) TxtThirdName.Focus();
    }

    /// <summary>确认添加第三方账号：昵称 + 认证服务器地址。</summary>
    private void BtnThirdConfirm_Click(object sender, RoutedEventArgs e)
    {
        var name = TxtThirdName.Text.Trim();
        var server = TxtThirdServer.Text.Trim();
        if (!ValidateAccountName(name, "thirdparty", null)) return;
        if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            ThemedMsg.Show(this, "认证服务器地址必须以 https:// 开头。", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var acc = new AccountEntry { Type = "thirdparty", Name = name, AuthServer = server };
        _config.Accounts.Add(acc);
        TxtThirdName.Text = "";
        TxtThirdServer.Text = "";
        PanelThirdParty.Visibility = Visibility.Collapsed;
        SwitchAccount(acc);
        SetStatus($"已添加第三方账号 {name}");
    }

    /// <summary>改用在线头像（清空账号自定义头像，回到玩家名头像）。</summary>
    private void BtnUseOnlineAvatar_Click(object sender, RoutedEventArgs e) => SetCurrentAccountAvatar(string.Empty);

    /// <summary>选择本地图片作为当前账号头像，复制到用户目录后存绝对路径。</summary>
    private void BtnCustomAvatar_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentAccount() is null)
        {
            SetStatus("请先添加一个账号");
            return;
        }
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择头像图片",
            Filter = "图片文件|*.png;*.jpg;*.jpeg|PNG 图片|*.png|JPG 图片|*.jpg;*.jpeg",
            Multiselect = false
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            var dir = Path.Combine(ConfigService.UserDataDir, "avatars");
            Directory.CreateDirectory(dir);
            var ext = string.IsNullOrWhiteSpace(Path.GetExtension(dlg.FileName)) ? ".png" : Path.GetExtension(dlg.FileName);
            var dest = Path.Combine(dir, $"custom_{Guid.NewGuid():N}{ext}");
            File.Copy(dlg.FileName, dest, true);
            SetCurrentAccountAvatar(dest);
        }
        catch (Exception ex)
        {
            ThemedMsg.Show(this, $"设置头像失败：{ex.Message}", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>主页账户区整块可点：进入账号管理页。</summary>
    private void HomeAccountCard_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ShowPage(Page_Accounts);
    }

    /// <summary>「切换 ▾」按钮：弹出账号快切列表。</summary>
    private void BtnSwitchAccount_Click(object sender, RoutedEventArgs e)
    {
        BuildSwitchList();
        PopupAccountSwitch.IsOpen = true;
    }

    // ===================== 页面导航 =====================

    private int _currentPageIndex = 0;
    private FrameworkElement? _currentPage;

    private FrameworkElement[]? _allPages;
    private FrameworkElement[] AllPages => _allPages ??=
        new[] { Page_Launch, Page_Download, Page_Multiplayer, Page_Friends, Page_Settings, Page_More, Page_VersionSettings, Page_ModDetail, Page_Accounts };

    private FrameworkElement? FindVisiblePage() => AllPages.FirstOrDefault(p => p.Visibility == Visibility.Visible);

    private void ShowPage(FrameworkElement page, int? pageIndex = null)
    {
        // 回到主页时刷新仪表盘（统计、最近游玩与当前版本）
        if (page == Page_Launch) RefreshDashboard();
        // 已经停留在当前页：不重复触发切换动画
        if (page == _currentPage) return;

        var index = pageIndex ?? PageIndex(page);
        var direction = index >= _currentPageIndex ? 1 : -1;
        var oldPage = _currentPage ?? FindVisiblePage();

        _currentPage = page;
        _currentPageIndex = index;
        // 好友页：进入时启动状态/邀请轮询，离开时停止（心跳计时器不受影响，继续后台运行）
        if (page == Page_Friends) StartFriendsRefresh();
        else StopFriendsRefresh();
        // 离开启动页时收起头像引导气泡，避免遮挡其它页面
        if (page != Page_Launch) DismissBubble(FindBubble("avatar"));

        // 目标页可能正处于退场动画中（快速来回点击）：先清掉它的动画并复位，
        // 避免被上一次退场的 Completed 折叠掉
        page.BeginAnimation(UIElement.OpacityProperty, null);
        if (page.RenderTransform is TranslateTransform pt)
            pt.BeginAnimation(TranslateTransform.XProperty, null);

        // 折叠除目标页与旧页外的所有页面；旧页保留可见用于退场动画，结束后再折叠
        foreach (var p in AllPages)
        {
            if (p == page || p == oldPage) continue;
            p.Visibility = Visibility.Collapsed;
        }
        // 离开主页时关掉账号快切弹层，否则 Popup 会悬在其它页面上方
        if (PopupAccountSwitch != null && page != Page_Launch) PopupAccountSwitch.IsOpen = false;
        page.Visibility = Visibility.Visible;

        if (!_animationsEnabled)
        {
            if (oldPage != null && oldPage != page) oldPage.Visibility = Visibility.Collapsed;
            if (page.RenderTransform is TranslateTransform t0) t0.X = 0;
            page.Opacity = 1;
            return;
        }

        // 旧页向行进反方向滑出 + 淡出；新页从行进方向滑入 + 淡入 → 左右切换都连贯
        if (oldPage != null && oldPage != page)
            UiAnimations.PageExit(oldPage, direction);
        UiAnimations.PageTransition(page, direction);
        if (page == Page_Launch && oldPage != page)
            PlayDashboardEnterAnimation();
    }

    private int PageIndex(FrameworkElement page)
    {
        if (page == Page_Launch) return 0;
        if (page == Page_Download) return 1;
        if (page == Page_Multiplayer) return 2;
        if (page == Page_Friends) return 3;
        if (page == Page_Settings) return 4;
        if (page == Page_More) return 5;
        // 账号管理页由头像进入，没有侧边栏按钮；索引 6 只影响切换动画方向
        if (page == Page_Accounts) return 6;
        // 版本设置 / 模组详情等子页同样按「比更多页更深」处理，保持胶囊动画方向语义
        return 6;
    }

    private void Nav_Launch_Click(object sender, RoutedEventArgs e)
    {
        ShowPage(Page_Launch, 0);
        HighlightNavButton(BtnNavLaunch);
    }

    private void Nav_Download_Click(object sender, RoutedEventArgs e)
    {
        ShowPage(Page_Download, 1);
        HighlightNavButton(BtnNavDownload);
        // 下载页刚从隐藏变为可见，等布局完成后再把胶囊对准当前选中项
        Dispatcher.BeginInvoke(new Action(() =>
        {
            SyncVanillaFilterPill(false);
            SyncDownloadCategoryPill(false);
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void Nav_Multiplayer_Click(object sender, RoutedEventArgs e)
    {
        ShowPage(Page_Multiplayer, 2);
        HighlightNavButton(BtnNavMultiplayer);
        RefreshOnlinePage();
    }

    private void Nav_Friends_Click(object sender, RoutedEventArgs e)
    {
        ShowPage(Page_Friends, 3);
        HighlightNavButton(BtnNavFriends);
    }

    private void Nav_Settings_Click(object sender, RoutedEventArgs e)
    {
        ShowPage(Page_Settings, 4);
        HighlightNavButton(BtnNavSettings);
        Dispatcher.BeginInvoke(new Action(() => SyncSettingsTabPill(false)),
            System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void Nav_More_Click(object sender, RoutedEventArgs e)
    {
        ShowPage(Page_More, 5);
        HighlightNavButton(BtnNavMore);
        UpdateSocialDetection();
        FadeInContent(Page_More, 10);
    }

    private void ResyncNavPill()
    {
        if (!IsSideBarLayout || _currentPageIndex is < 0 or > 5) return;
        var button = _currentPageIndex switch
        {
            0 => BtnNavLaunch,
            1 => BtnNavDownload,
            2 => BtnNavMultiplayer,
            3 => BtnNavFriends,
            4 => BtnNavSettings,
            5 => BtnNavMore,
            _ => null
        };
        if (button != null) HighlightNavButton(button);
    }

    /// <summary>侧边栏布局下的选中反馈：仅高亮当前页按钮，不再做顶部胶囊滑动。</summary>
    private void HighlightNavButton(Button? button)
    {
        if (!IsSideBarLayout || button == null) return;
        foreach (var b in SideNavButtons)
        {
            var selected = ReferenceEquals(b, button);
            // 中性半透明灰：在白色侧栏与深灰侧栏上都可见
            b.Background = selected ? new SolidColorBrush(Color.FromArgb(45, 136, 136, 136)) : Brushes.Transparent;
            b.FontWeight = selected ? FontWeights.Bold : FontWeights.Normal;
        }
    }

    // ===================== 更多页：鸣谢与主页跳转 =====================

    private const string OwnerName = "曙光鸽鸽";

    private void BtnJumpHome_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.ContextMenu != null)
        {
            btn.ContextMenu.PlacementTarget = btn;
            btn.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            btn.ContextMenu.IsOpen = true;
        }
    }

    private static string SocialDisplayName(string platform) => platform switch
    {
        "douyin" => "抖音",
        "kuaishou" => "快手",
        "bilibili" => "哔哩哔哩",
        _ => platform
    };

    private void UpdateSocialDetection()
    {
        var states = SocialPlatforms
            .Select(p => $"{SocialDisplayName(p)}：{(SocialLinkService.IsClientInstalled(p) ? "已安装" : "未安装")}");
        TxtSocialDetection.Text = "客户端检测　" + string.Join("　|　", states);
    }

    /// <summary>优先通过已安装客户端的 URL 协议打开；检测不到或协议失效时回退网页搜索。</summary>
    private void JumpSocial_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem item) return;
        var platform = item.Tag?.ToString() ?? "";
        var name = SocialDisplayName(platform);
        try
        {
            if (SocialLinkService.TryOpenClient(platform, OwnerName, out var protocol))
            {
                SetStatus($"已通过{name}客户端协议打开；若未自动定位，请搜索：{OwnerName}（{protocol}://）");
                return;
            }

            SocialLinkService.OpenWebSearch(platform, OwnerName);
            SetStatus($"未检测到可用的{name}客户端，已在浏览器中搜索：{OwnerName}");
        }
        catch (Exception ex)
        {
            ThemedMsg.Show($"打开{name}失败：{ex.Message}", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            SetStatus($"打开{name}失败");
        }
    }

    /// <summary>顶部栏布局下的导航胶囊（侧边栏布局不再使用，直接高亮按钮即可）。</summary>
    private void AnimateNavIndicator(Button? button, bool animate = true)
    {
        // 侧边栏布局已用 HighlightNavButton 处理选中态；这里只兼容旧顶部栏（无胶囊时退化为高亮）
        HighlightNavButton(button);
    }

    /// <summary>原版游戏分类筛选的胶囊滑动。</summary>
    private void AnimateVanillaFilterPill(Button? button, bool animate = true)
    {
        if (button == null || VanillaFilterPill == null || VanillaFilterHost == null) return;
        try
        {
            var point = button.TranslatePoint(new Point(0, 0), VanillaFilterHost);
            double targetWidth = button.ActualWidth;
            if (targetWidth <= 0) return;

            if (!animate || !_animationsEnabled)
            {
                VanillaFilterPill.Width = targetWidth;
                VanillaFilterTransform.X = point.X;
                return;
            }

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            VanillaFilterPill.BeginAnimation(WidthProperty,
                new DoubleAnimation(VanillaFilterPill.ActualWidth, targetWidth, TimeSpan.FromMilliseconds(200))
                { EasingFunction = ease });
            VanillaFilterTransform.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(VanillaFilterTransform.X, point.X, TimeSpan.FromMilliseconds(220))
                { EasingFunction = ease });
        }
        catch { /* 布局未完成时忽略 */ }
    }

    /// <summary>按当前筛选值把胶囊直接对准对应按钮（无动画）。</summary>
    private void SyncVanillaFilterPill(bool animate)
    {
        var map = new Dictionary<string, Button>
        {
            ["all"] = VFilterAll,
            ["release"] = VFilterRelease,
            ["snapshot"] = VFilterSnapshot,
            ["old"] = VFilterOld,
            ["april"] = VFilterApril
        };
        if (!map.TryGetValue(_currentVanillaFilter ?? "all", out var btn) || btn == null)
            btn = VFilterAll;
        AnimateVanillaFilterPill(btn, animate);
    }

    /// <summary>纵向列表的滑动胶囊（下载分类 / 设置分类）。</summary>
    private static void SlideVerticalPill(Border? pill, TranslateTransform? transform,
        Button? button, FrameworkElement? host, bool animate = true)
    {
        if (pill == null || transform == null || button == null || host == null) return;
        try
        {
            var point = button.TranslatePoint(new Point(0, 0), host);
            double targetHeight = button.ActualHeight;
            if (targetHeight <= 0) return;

            if (!animate || !_animationsEnabled)
            {
                pill.Height = targetHeight;
                transform.Y = point.Y;
                return;
            }

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            pill.BeginAnimation(FrameworkElement.HeightProperty,
                new DoubleAnimation(pill.ActualHeight, targetHeight, TimeSpan.FromMilliseconds(200))
                { EasingFunction = ease });
            transform.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(transform.Y, point.Y, TimeSpan.FromMilliseconds(220))
                { EasingFunction = ease });
        }
        catch { /* 布局未完成时忽略 */ }
    }

    private Button? FindDownloadCategoryButton(string tag) => tag switch
    {
        "mod" => DCatMod,
        "modpack" => DCatModpack,
        "resourcepack" => DCatResourcepack,
        "shader" => DCatShader,
        "datapack" => DCatDatapack,
        "world" => DCatWorld,
        "java" => DCatJava,
        _ => DCatVanilla
    };

    private Button? FindSettingsTabButton(string tag) => tag switch
    {
        "theme" => GTabTheme,
        "download" => GTabDownload,
        "update" => GTabUpdate,
        _ => GTabLaunch
    };

    private void SyncDownloadCategoryPill(bool animate) =>
        SlideVerticalPill(DCatPill, DCatPillTransform,
            FindDownloadCategoryButton(_currentSearchType), DCatHost, animate);

    private void SyncSettingsTabPill(bool animate) =>
        SlideVerticalPill(GTabPill, GTabPillTransform,
            FindSettingsTabButton(_currentSettingsTab), GTabHost, animate);

    private Button? FindVersionTabButton(string tag) => tag switch
    {
        "settings" => VTabSettings,
        "mods" => VTabMods,
        "resourcepack" => VTabResourcepack,
        "shader" => VTabShader,
        "world" => VTabWorld,
        "server" => VTabServer,
        _ => VTabOverview
    };

    private void SyncVersionTabPill(bool animate) =>
        SlideVerticalPill(VTabPill, VTabPillTransform,
            FindVersionTabButton(_currentVersionTab), VTabHost, animate);

    /// <summary>内容区淡入 + 轻微上移，用于分类/标签切换（PCL 式过渡）。</summary>
    private static void FadeInContent(FrameworkElement? element, double offsetY = 8)
    {
        if (element == null) return;
        try
        {
            element.Opacity = 0;
            var transform = element.RenderTransform as TranslateTransform;
            if (transform == null)
            {
                transform = new TranslateTransform();
                element.RenderTransform = transform;
            }
            transform.Y = offsetY;
            if (!_animationsEnabled)
            {
                element.Opacity = 1;
                transform.Y = 0;
                return;
            }

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            element.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
            transform.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(offsetY, 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        }
        catch { /* 布局未完成时忽略 */ }
    }

    private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    /// <summary>滚轮减速系数：0.3 表示一档滚轮约滚动原来的三成距离。</summary>
    private const double ScrollWheelFactor = 0.30;

    private void Window_PreviewMouseWheelSlow(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled) return;
        var sv = FindParentScrollViewer(e.OriginalSource as DependencyObject);
        if (sv == null || sv.ScrollableHeight <= 0) return;
        // 自己接管滚动：按比例折算偏移量，避免默认一次滚 3 行过快
        sv.ScrollToVerticalOffset(sv.VerticalOffset - e.Delta * ScrollWheelFactor);
        e.Handled = true;
    }

    private static ScrollViewer? FindParentScrollViewer(DependencyObject? start)
    {
        while (start != null)
        {
            if (start is ScrollViewer sv) return sv;
            start = start is Visual || start is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(start)
                : LogicalTreeHelper.GetParent(start);
        }
        return null;
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && e.Key is >= Key.D1 and <= Key.D6)
        {
            var index = e.Key - Key.D1;
            ShowPage(NavPages[index], index);
            // 侧边栏可见按钮顺序：0 启动, 1 下载, 2 联机, 3 好友, 4 设置, 5 更多——与 NavPages 完全一致
            if (IsSideBarLayout && index < SideNavButtons.Length)
                HighlightNavButton(SideNavButtons[index]);
            if (index == 5) UpdateSocialDetection();
            if (index == 4) SyncSettingsTabPill(false);
            if (index == 2) RefreshOnlinePage();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F5)
        {
            if (Page_Download.IsVisible)
            {
                if (_currentSearchType == "vanilla") _ = LoadOnlineVersionsAsync(force: true);
                else if (_currentSearchType == "java") LoadLocalJavaList();
                else if (_currentSearchType == "world") LoadWorldList();
                else _ = LoadModrinthAsync();
            }
            else if (Page_Launch.IsVisible) _ = RefreshLocalVersionsAsync();
            else if (Page_More.IsVisible) UpdateSocialDetection();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (Page_ModDetail.IsVisible) ShowPage(Page_Download);
            else if (Page_VersionSettings.IsVisible) ShowPage(Page_Launch);
            else if (Page_Accounts.IsVisible) ShowPage(Page_Launch);
            else return;
            e.Handled = true;
        }
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>「启动后自动退出启动器」路径关闭时跳过「终止游戏」确认框。</summary>
    private bool _suppressClosePrompt;

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        ThemeService.Applied -= OnThemeApplied;
        ThemeService.StopWatching();
        if (_gameProcess != null && !_gameProcess.HasExited && !_suppressClosePrompt)
        {
            var r = ThemedMsg.Show("游戏正在运行，关闭启动器将终止游戏进程。确定关闭吗？",
                "确认关闭", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) { e.Cancel = true; return; }
            try { _gameProcess.Kill(); } catch { }
        }
        // 气泡提示在确认关闭之后才拆；用户点「否」留在窗口时引导仍然可用
        StopBubbleHints();
        _gameProcess?.Dispose();
        _gameProcess = null;
        // 联机页本地服务器：窗口关闭前发 stop，超时再强杀兜底
        TryCloseServerOnExit();
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // 点击按钮/输入框时不触发拖拽，避免误触
        var fe = e.OriginalSource as DependencyObject;
        while (fe != null)
        {
            if (fe is Button || fe is TextBox) return;
            fe = VisualTreeHelper.GetParent(fe);
        }
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    /// <summary>Win11 原生圆角（不使用分层窗口，避免破坏 ComboBox 弹出与 TextBox 实时输入）。</summary>
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        if (Environment.OSVersion.Version.Build < 22000) return; // Win11 以下无系统圆角
        try
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            int preference = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref preference, sizeof(int));
        }
        catch { /* 不支持则忽略 */ }
    }

    // ===================== 登录 =====================

    /// <summary>
    /// 微软登录主流程（主页 / 设置页 / 账号页共用）：失败时询问是否清缓存重试，返回最终是否登录成功。
    /// </summary>
    private async Task<bool> DoMicrosoftLoginAsync()
    {
        try
        {
            SetStatus("正在打开微软登录窗口...");
            SetBusy(true);

            var session = await _launchService.LoginMicrosoftAsync();
            if (session != null)
            {
                ApplyMicrosoftSession(session);
                SetStatus($"登录成功：{session.Username}");
                return true;
            }
            SetStatus("微软登录未完成");
            return false;
        }
        catch (Exception ex)
        {
            var detail = LaunchService.DescribeLoginException(ex);
            var r = ThemedMsg.Show(
                detail + "\n\n是否清除本地登录缓存后重新登录？",
                "登录失败", MessageBoxButton.YesNo, MessageBoxImage.Warning);

            if (r == MessageBoxResult.Yes)
            {
                try
                {
                    await _launchService.ClearMicrosoftAccountAsync();
                    _config.IsMicrosoftLoggedIn = false;
                    ConfigService.SaveGlobal(_config);

                    var session = await _launchService.LoginMicrosoftAsync();
                    if (session != null)
                    {
                        ApplyMicrosoftSession(session);
                        SetStatus($"登录成功：{session.Username}");
                        return true;
                    }
                }
                catch (Exception retryEx)
                {
                    ThemedMsg.Show(LaunchService.DescribeLoginException(retryEx), "仍然登录失败",
                        MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            SetStatus("微软登录失败");
            return false;
        }
        finally
        {
            SetBusy(false);
        }
    }

    /// <summary>
    /// 登录成功后写入会话，并同步账号条目：本机只支持一个微软账号，
    /// 已存在就直接替换（名字回到档案名、清掉自定义头像），否则新建一条。
    /// </summary>
    private void ApplyMicrosoftSession(MSession session)
    {
        var name = string.IsNullOrWhiteSpace(session.Username) ? "Steve" : session.Username!;
        _session = session;
        _config.IsMicrosoftLoggedIn = true;
        _config.LastUsername = name;

        var entry = _config.Accounts.FirstOrDefault(a => a.Type == "microsoft");
        if (entry == null)
        {
            entry = new AccountEntry { Type = "microsoft", Name = name };
            _config.Accounts.Add(entry);
        }
        else
        {
            entry.Name = name;
            entry.Avatar = string.Empty;
        }
        _config.CurrentAccountId = entry.Id;
        ConfigService.SaveGlobal(_config);
        ApplySessionToUI();
    }

    /// <summary>设置页「重新登录微软」入口。</summary>
    private async void BtnMicrosoftLogin_Click(object sender, RoutedEventArgs e)
    {
        var ok = await DoMicrosoftLoginAsync();
        if (ok) ThemedMsg.Show($"微软账号登录成功：{_session.Username}", "登录成功",
            MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void BtnClearMsCache_Click(object sender, RoutedEventArgs e)
    {
        var r = ThemedMsg.Show("将清除本启动器保存的微软账号缓存（不会影响你的微软账号本身）。继续吗？",
            "确认", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r != MessageBoxResult.Yes) return;

        try
        {
            await _launchService.ClearMicrosoftAccountAsync();
            _config.IsMicrosoftLoggedIn = false;
            ConfigService.SaveGlobal(_config);
            SetStatus("已清除微软登录缓存");
            ThemedMsg.Show("已清除微软登录缓存，请重新登录。", "完成",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ThemedMsg.Show($"清除失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // 原「离线登录 / 确认昵称」入口已迁到账号管理页（BtnAddOffline_Click / RenameAccount）

    private void TxtSearchQuery_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _ = LoadModrinthAsync();
            e.Handled = true;
        }
    }

    private void TxtVanillaSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ApplyOnlineVersionFilter();
            e.Handled = true;
        }
    }

    // 头像 / 图标缓存：下载续体可能在非 UI 线程写入，必须用并发字典
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, BitmapImage> AvatarCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, BitmapImage> IconCache = new(StringComparer.OrdinalIgnoreCase);

    private static BitmapImage? _defaultAvatar;
    private static BitmapImage DefaultAvatar => _defaultAvatar ??= LoadPackImage("/Assets/avatar-default.png");

    private static BitmapImage LoadPackImage(string path)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.UriSource = new Uri("pack://application:,,," + path);
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private static string AvatarCacheDir =>
        Path.Combine(ConfigService.UserDataDir, "avatars");

    private static string AvatarCacheFile(string name)
    {
        var safe = string.Join("_", name.Split(Path.GetInvalidFileNameChars()));
        return Path.Combine(AvatarCacheDir, safe + ".png");
    }

    private static BitmapImage? TryLoadCachedAvatar(string name)
    {
        try
        {
            var file = AvatarCacheFile(name);
            if (!File.Exists(file)) return null;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 100;
            bmp.UriSource = new Uri(file);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    private static void SaveAvatarCache(string name, byte[] bytes)
    {
        try
        {
            Directory.CreateDirectory(AvatarCacheDir);
            File.WriteAllBytes(AvatarCacheFile(name), bytes);
        }
        catch { /* 缓存写入失败不影响使用 */ }
    }

    /// <summary>两处头像（侧边栏 / 主页账户区）始终显示同一张图。</summary>
    private void SetAvatarSources(ImageSource source)
    {
        ImgAvatar.Source = source;
        if (ImgHomeAvatar != null) ImgHomeAvatar.Source = source;
    }

    /// <summary>
    /// 异步加载头像：优先本地缓存，其次（仅在用户允许在线头像时）从 minotar.net 拉取并缓存到本地。
    /// 用户关闭在线头像或加载失败时使用内置占位图，不外联。
    /// </summary>
    private async void LoadAvatarAsync(string name)
    {
        // 已在皮肤页选择皮肤时，头像直接显示所选皮肤的正脸
        if (TryApplySelectedSkinAvatar()) return;
        if (string.IsNullOrWhiteSpace(name)) name = "Steve";

        if (AvatarCache.TryGetValue(name, out var cached))
        {
            SetAvatarSources(cached);
            return;
        }

        var local = TryLoadCachedAvatar(name);
        if (local != null)
        {
            AvatarCache[name] = local;
            SetAvatarSources(local);
            return;
        }

        if (!_config.UseOnlineAvatar)
        {
            SetAvatarSources(DefaultAvatar);
            return;
        }

        try
        {
            var url = $"https://minotar.net/helm/{Uri.EscapeDataString(name)}/100.png";
            var bytes = await DownloadHttp.GetByteArrayAsync(url).ConfigureAwait(false);
            var bmp = new BitmapImage();
            using (var ms = new MemoryStream(bytes))
            {
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 100;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze(); // 冻结后可跨线程安全赋值给 UI
            }
            SaveAvatarCache(name, bytes);
            AvatarCache[name] = bmp;
            await Dispatcher.InvokeAsync(() => SetAvatarSources(bmp));
        }
        catch
        {
            // 头像加载失败不影响使用：显示占位图
            await Dispatcher.InvokeAsync(() => SetAvatarSources(DefaultAvatar));
        }
    }

    /// <summary>异步加载任意图标：解码尺寸受限、冻结并按 URL 缓存，避免阻塞 UI 与重复下载。</summary>
    private async void LoadIconAsync(Image target, string url, int decodeWidth = 64)
    {
        if (IconCache.TryGetValue(url, out var cached))
        {
            target.Source = cached;
            return;
        }
        try
        {
            var bytes = await DownloadHttp.GetByteArrayAsync(url).ConfigureAwait(false);
            var bmp = new BitmapImage();
            using (var ms = new MemoryStream(bytes))
            {
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = decodeWidth;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
            }
            IconCache[url] = bmp;
            await Dispatcher.InvokeAsync(() => target.Source = bmp);
        }
        catch
        {
            // 图标加载失败不影响使用
        }
    }

    /// <summary>
    /// 把当前账号同步到界面：三处头像、主页账户区名字与类型、账号页列表与快切弹层。
    /// 不再提供主页直接改名（改名为账号页职责）。
    /// </summary>
    private void ApplySessionToUI()
    {
        var acc = CurrentAccount();
        if (acc is null)
        {
            // 未添加任何账号：主页显示引导文案，点击头像区即可进账号页
            TxtHomePlayerName.Text = "未添加账号";
            TxtHomeAccountType.Text = "未登录";
            SetAvatarSources(DefaultAvatar);
            BuildAccountList();
            BuildBuiltinAvatarList();
            BuildSwitchList();
            RefreshDashboard();
            return;
        }

        TxtHomePlayerName.Text = acc.Name;
        TxtHomeAccountType.Text = AccountTypeDisplay(acc.Type);

        // 头像优先级：账号自定义头像 > 皮肤页所选皮肤正脸 > 在线 / 缓存头像 > 占位图
        var custom = AccountAvatarImage(acc);
        if (custom != null) SetAvatarSources(custom);
        else LoadAvatarAsync(string.IsNullOrWhiteSpace(acc.Name) ? "Steve" : acc.Name);

        BuildAccountList();
        BuildBuiltinAvatarList();
        BuildSwitchList();
        RefreshDashboard();
    }

    // ===================== 主页仪表盘 =====================

    private const string MojangManifestUrl = "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";
    private static readonly HttpClient DashNewsHttp = AppInfo.CreateHttpClient(TimeSpan.FromSeconds(10));
    private bool _dashNewsLoading;
    private DateTime _dashNewsLastAttempt = DateTime.MinValue;
    private string _dashLatestRelease = "";
    private string _dashLatestSnapshot = "";

    private Brush DashTextPrimary => TryFindResource("TextPrimary") as Brush ?? Brushes.Black;
    private Brush DashTextSecondary => TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;
    private Brush DashTextMuted => TryFindResource("TextMutedColor") as Brush ?? Brushes.Gray;

    /// <summary>刷新主页仪表盘：问候语、游玩统计、最近游玩与版本动态。</summary>
    private void RefreshDashboard()
    {
        if (TxtGreeting is null || DashRecentHost is null) return;

        var records = PlaytimeService.GetAll();
        var totalSeconds = records.Sum(r => r.Seconds);
        var totalLaunches = records.Sum(r => r.Launches);

        TxtStatPlaytime.Text = FormatPlayDuration(totalSeconds);
        TxtStatLaunches.Text = totalLaunches + " 次";
        TxtStatVersions.Text = _selectableVersions.Count + " 个";
        TxtDashVersion.Text = "SGCL " + AppInfo.DisplayVersion;

        var rawName = CurrentAccount()?.Name;
        if (string.IsNullOrWhiteSpace(rawName))
            rawName = string.IsNullOrWhiteSpace(_session.Username) ? _config.LastUsername : _session.Username;
        var hasName = !string.IsNullOrWhiteSpace(rawName);
        var name = hasName ? rawName : "玩家";
        var hour = DateTime.Now.Hour;
        var greeting = hour < 5 ? "夜深了" : hour < 11 ? "早上好" : hour < 14 ? "中午好" : hour < 18 ? "下午好" : "晚上好";
        // 还没有任何账号：直接提示点击头像进入账号管理页
        TxtGreeting.Text = hasName ? $"{greeting}，{name}" : $"{greeting}，请点击头像添加账号";

        var current = CmbLocalVersions.SelectedItem?.ToString();
        var versionCount = _selectableVersions.Count;
        TxtGreetingSub.Text = versionCount == 0
            ? "还没有安装游戏版本，从下方快捷入口开始吧。"
            : string.IsNullOrEmpty(current)
                ? $"已安装 {versionCount} 个版本，随时可以开始游戏。"
                : $"当前版本 {current} · 已安装 {versionCount} 个版本";

        BuildRecentPlayItems(records.Where(r => r.Launches > 0).Take(4).ToList());
        _ = RefreshDashboardNewsAsync();
    }

    private void BuildRecentPlayItems(List<PlaytimeRecord> recent)
    {
        DashRecentHost.Children.Clear();
        if (recent.Count == 0)
        {
            DashRecentHost.Children.Add(new TextBlock
            {
                Text = "还没有游玩记录。启动一次游戏后，这里会显示最近玩过的版本与时长。",
                FontSize = 12.5,
                Foreground = DashTextMuted,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 3)
            });
            return;
        }

        var accent = TryFindResource("AccentText") as Brush ?? DashTextPrimary;
        foreach (var rec in recent)
        {
            var installed = _installedVersionsCache.Contains(rec.Version);
            var row = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 2, 0, 2),
                Background = Brushes.Transparent,
                Cursor = installed ? Cursors.Hand : Cursors.Arrow,
                ToolTip = installed ? "点击切换到该版本" : "当前游戏目录中没有这个版本"
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel();
            left.Children.Add(new TextBlock
            {
                Text = rec.Version,
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                Foreground = installed ? DashTextPrimary : DashTextMuted,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            left.Children.Add(new TextBlock
            {
                Text = $"{FormatRelativeTime(rec.LastPlayed)} · {FormatPlayDuration(rec.Seconds)} · 启动 {rec.Launches} 次",
                FontSize = 11.5,
                Foreground = DashTextSecondary,
                Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            grid.Children.Add(left);

            var right = new TextBlock
            {
                Text = installed ? "继续 →" : "未安装",
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Foreground = installed ? accent : DashTextMuted,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0)
            };
            Grid.SetColumn(right, 1);
            grid.Children.Add(right);
            row.Child = grid;

            if (installed)
            {
                var version = rec.Version;
                row.MouseEnter += (_, _) =>
                {
                    row.Background = TryFindResource("AccentLight") as Brush ?? row.Background;
                    UiAnimations.NudgeX(row, 3, 150);
                };
                row.MouseLeave += (_, _) =>
                {
                    row.Background = Brushes.Transparent;
                    UiAnimations.NudgeX(row, 0, 180);
                };
                row.MouseLeftButtonDown += (_, _) => SelectLocalVersion(version);
            }
            DashRecentHost.Children.Add(row);
        }
    }

    private void SelectLocalVersion(string version)
    {
        if (!CmbLocalVersions.Items.Contains(version)) return;
        if (!Equals(CmbLocalVersions.SelectedItem, version))
        {
            CmbLocalVersions.SelectedItem = version;
            UpdateVersionSelector();
        }
        SetStatus($"已切换到版本 {version}");
        RefreshDashboard();
    }

    /// <summary>主页仪表盘各区块错峰入场（返回主页或首次进入时播放）。</summary>
    private void PlayDashboardEnterAnimation()
    {
        if (!UiAnimations.Enabled || DashGreeting is null) return;
        UiAnimations.StaggerFadeIn(new FrameworkElement[]
        {
            DashGreeting, DashStats, DashRecentCard, DashLinksCard, DashNewsCard
        }, 300, 45);
    }

    private void DashAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        var action = btn.Tag?.ToString() ?? "";
        if (action.StartsWith("dash:", StringComparison.Ordinal)) action = action[5..];
        switch (action)
        {
            case "download-game":
                ShowDownloadCategory(DCatVanilla);
                break;
            case "browse-mod":
                ShowDownloadCategory(DCatMod);
                break;
            case "import-modpack":
                BtnImportModpack_Click(btn, new RoutedEventArgs());
                break;
            case "news":
                BtnOpenNews_Click(btn, new RoutedEventArgs());
                break;
            case "game-folder":
                OpenFolder(string.IsNullOrWhiteSpace(_config.GamePath) ? "." : _config.GamePath);
                break;
            case "logs":
                BtnOpenLogViewer_Click(btn, new RoutedEventArgs());
                break;
        }
    }

    /// <summary>切换到下载页并选中指定分类（与左侧分类按钮的高亮胶囊同步）。</summary>
    private void ShowDownloadCategory(Button categoryButton)
    {
        ShowPage(Page_Download, 1);
        HighlightNavButton(BtnNavDownload);
        DownloadCategory_Click(categoryButton, new RoutedEventArgs());
        Dispatcher.BeginInvoke(new Action(() =>
        {
            SyncVanillaFilterPill(false);
            SyncDownloadCategoryPill(false);
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void DashNews_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        BtnOpenNews_Click(sender, new RoutedEventArgs());
    }

    private async Task RefreshDashboardNewsAsync()
    {
        if (_dashNewsLoading) return;
        if (!string.IsNullOrEmpty(_dashLatestRelease))
        {
            ApplyDashboardNews();
            return;
        }
        if (DateTime.UtcNow - _dashNewsLastAttempt < TimeSpan.FromMinutes(1)) return;
        _dashNewsLastAttempt = DateTime.UtcNow;
        _dashNewsLoading = true;
        try
        {
            var json = await DashNewsHttp.GetStringAsync(MojangManifestUrl);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("latest", out var latest) && latest.ValueKind == JsonValueKind.Object)
            {
                _dashLatestRelease = latest.TryGetProperty("release", out var rel) ? rel.GetString() ?? "" : "";
                _dashLatestSnapshot = latest.TryGetProperty("snapshot", out var snap) ? snap.GetString() ?? "" : "";
                ApplyDashboardNews();
            }
        }
        catch
        {
            if (string.IsNullOrEmpty(_dashLatestRelease) && TxtDashNewsSub != null)
                TxtDashNewsSub.Text = "暂时无法连接 Mojang，点击可打开版本动态重试";
        }
        finally
        {
            _dashNewsLoading = false;
        }
    }

    private void ApplyDashboardNews()
    {
        if (string.IsNullOrEmpty(_dashLatestRelease)) return;
        TxtDashNewsTitle.Text = $"最新正式版 {_dashLatestRelease}";
        TxtDashNewsSub.Text = string.IsNullOrEmpty(_dashLatestSnapshot)
            ? "点击查看完整版本动态"
            : $"最新快照 {_dashLatestSnapshot} · 点击查看完整版本动态";
    }

    private static string FormatPlayDuration(long seconds)
    {
        if (seconds <= 0) return "0 分钟";
        if (seconds < 60) return $"{seconds} 秒";
        var span = TimeSpan.FromSeconds(seconds);
        return span.TotalHours >= 1 ? $"{(int)span.TotalHours} 小时 {span.Minutes} 分" : $"{span.Minutes} 分钟";
    }

    private static string FormatRelativeTime(DateTime time)
    {
        var local = time.Kind == DateTimeKind.Utc ? time.ToLocalTime() : time;
        var days = (DateTime.Today - local.Date).Days;
        return days switch
        {
            <= 0 => "今天 " + local.ToString("HH:mm"),
            1 => "昨天 " + local.ToString("HH:mm"),
            < 7 => $"{days} 天前",
            _ => local.ToString("yyyy-MM-dd")
        };
    }

    // ===================== 启动游戏 =====================

    private async void BtnLaunch_Click(object sender, RoutedEventArgs e)
    {
        var version = CmbLocalVersions.SelectedItem?.ToString();
        if (string.IsNullOrEmpty(version))
        {
            ThemedMsg.Show("未找到游戏版本，请先到「下载」页安装一个版本", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (CurrentAccount() is null)
        {
            ShowPage(Page_Accounts);
            ThemedMsg.Show("请先在「账号管理」中添加一个游戏账号，再启动游戏。", "还没有账号",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // 用“当前选中版本”的独立配置，而不是上次打开版本设置时的旧配置
        var isolated = IsVersionIsolated(version);
        var vCfg = ConfigService.LoadVersion(_config.GamePath, version);
        var ram = isolated
            ? (vCfg.RamMb > 0 ? vCfg.RamMb : _config.GlobalRamMb)
            : _config.GlobalRamMb;
        var java = isolated && !string.IsNullOrWhiteSpace(vCfg.JavaPath)
            ? vCfg.JavaPath
            : _config.JavaPath;

        try
        {
            BtnLaunch.IsEnabled = false;
            // 文件齐全就不再下载校验，直接启动
            var ready = _launchService.IsVersionReady(version);

            // 磁盘空间预检：需要下载时预留 6GB，避免下载到一半空间不足
            if (!ready && !HasEnoughDiskSpace(_config.GamePath, 6L * 1024 * 1024 * 1024))
            {
                if (ThemedMsg.Show($"游戏目录所在磁盘剩余空间不足 6 GB，可能无法完成下载。\n立即启动可能失败，是否仍要继续？",
                        "磁盘空间不足", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                {
                    SetStatus("已取消启动：磁盘空间不足");
                    return;
                }
            }

            SetStatus(ready ? $"正在启动 {version}..." : $"正在检查 {version} 所需文件...");
            SetBusy(true);

            // 离线模式：使用离线会话，不连接微软服务器
            var session = _config.OfflineMode
                ? MSession.CreateOfflineSession(string.IsNullOrWhiteSpace(_config.LastUsername) ? "Player" : _config.LastUsername)
                : _session;

            var option = LaunchService.BuildLaunchOption(
                session, ram, java,
                BuildEffectiveJvmArgs(),
                _config.WindowWidth,
                _config.WindowHeight,
                _config.FullScreen);
            var process = await _launchService.LaunchAsync(version, option, installIfNeeded: !ready);
            if (process == null)
            {
                SetStatus("启动失败：未能创建游戏进程");
                return;
            }

            // 修复：部分 CmlLib 版本返回“已构建但未启动”的 Process，这里兜底启动
            bool started;
            try { _ = process.Id; started = true; }
            catch (InvalidOperationException)
            {
                started = process.Start();
            }
            if (!started)
            {
                SetStatus("启动失败：无法创建游戏进程");
                return;
            }

            var startedAt = DateTime.Now;
            PlaytimeService.RecordStart(version);
            _gameProcess = process;
            _gameProcess.EnableRaisingEvents = true;
            _gameProcess.Exited += (_, _) => Dispatcher.Invoke(() =>
            {
                int exitCode = -1;
                try { exitCode = process.ExitCode; } catch { }
                var lived = DateTime.Now - startedAt;
                PlaytimeService.RecordEnd(version, lived);
                RefreshDashboard();
                if (exitCode != 0 || lived.TotalSeconds < 8)
                {
                    // 读取 latest.log / crash-reports 做本地诊断，给出可读原因
                    CrashReport report;
                    try { report = CrashDiagnosis.Analyze(_config.GamePath, version, exitCode); }
                    catch { report = new CrashReport(new[] { new CrashFinding("分析日志失败", "请手动打开日志查看报错。") }, null, null, ""); }
                    SetStatus($"游戏异常退出（退出码 {exitCode}）");
                    ShowCrashDialog(version, exitCode, report);
                }
                else
                {
                    SetStatus($"游戏已退出（{version}）");
                }
                // 仅当全局句柄仍指向本进程时才清空：旧游戏退出不能把新启动的游戏句柄抹掉
                if (ReferenceEquals(_gameProcess, process)) _gameProcess = null;
                process?.Dispose();
                BtnLaunch.IsEnabled = _gameProcess is not { HasExited: false };
                FriendsNotifyGameExit();
            });

            // 等游戏进程稳定存活后再提示“已启动”，避免刚创建进程就说已启动
            SetStatus($"正在启动 {version}...");
            await Task.Delay(1500);
            if (!process.HasExited)
            {
                SetStatus($"游戏已启动（{version}）");
                // 启动后自动退出启动器（可选）
                if (_config.QuitAfterLaunch)
                {
                    await Task.Delay(800);
                    // 自动退出路径不再弹「终止游戏」确认框，否则“自动退出”变成等用户点确定
                    _suppressClosePrompt = true;
                    Application.Current.Shutdown();
                }
            }
        }
        catch (Exception ex)
        {
            ThemedMsg.Show($"启动失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            SetStatus("启动失败");
        }
        finally
        {
            // 游戏运行期间保持禁用，防止二次启动覆盖 _gameProcess；进程退出回调里恢复
            BtnLaunch.IsEnabled = _gameProcess is not { HasExited: false };
            SetBusy(false);
        }
    }

    /// <summary>展示崩溃诊断结果：使用自绘的主题化窗口，替代系统 MessageBox。</summary>
    private void ShowCrashDialog(string version, int exitCode, CrashReport report)
    {
        Dialogs.CrashAnalysisWindow.Show(this, version, exitCode, report);
    }

    private void BtnOpenResources_Click(object sender, RoutedEventArgs e)
    {
        var win = new Dialogs.ResourcesWindow(_config.GamePath) { Owner = this };
        win.ShowDialog();
    }

    private void BtnOpenServers_Click(object sender, RoutedEventArgs e)
    {
        var win = new Dialogs.ServersWindow { Owner = this };
        win.ShowDialog();
    }

    private void BtnOpenNews_Click(object sender, RoutedEventArgs e)
    {
        var win = new Dialogs.NewsWindow { Owner = this };
        win.ShowDialog();
    }

    /// <summary>手动查看最近一次游戏崩溃的诊断结果；没有崩溃记录时窗口显示空态。</summary>
    private void BtnCrashAnalysis_Click(object sender, RoutedEventArgs e)
    {
        var version = CmbLocalVersions.SelectedItem?.ToString() ?? "";
        CrashReport report;
        try
        {
            report = CrashDiagnosis.Analyze(_config.GamePath, version, 0);
            // 既没有 crash-report 也没有 latest.log：视为无崩溃记录，走窗口空态分支
            if (report.CrashReportPath == null && report.LogPath == null)
                report = report with { Findings = Array.Empty<CrashFinding>() };
        }
        catch
        {
            report = new CrashReport(Array.Empty<CrashFinding>(), null, null, "");
        }
        Dialogs.CrashAnalysisWindow.Show(this, version, null, report);
    }

    /// <summary>批量检查 Mod 更新：计算本地 SHA-1 → 查询 Modrinth → 逐项确认下载替换。</summary>
    private bool _modUpdating;

    private async void BtnCheckModUpdates_Click(object sender, RoutedEventArgs e)
    {
        // 重入保护：第二轮会覆盖上一轮的备份，两个循环还会互相移动同一文件
        if (_modUpdating) return;
        _modUpdating = true;
        try
        {
            await CheckModUpdatesCoreAsync();
        }
        finally
        {
            _modUpdating = false;
        }
    }

    private async Task CheckModUpdatesCoreAsync()
    {
        if (string.IsNullOrEmpty(_managingVersion)) return;
        var modsDir = ResolveManagingModsDir();
        if (!Directory.Exists(modsDir))
        {
            ThemedMsg.Show("当前版本还没有 Mod 目录。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var jars = Directory.GetFiles(modsDir, "*.jar")
            .Where(f => !f.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (jars.Count == 0)
        {
            ThemedMsg.Show("没有启用的 Mod 可供检查。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            SetBusy(true);
            SetStatus("正在计算文件哈希并查询更新…");

            var hashes = new List<(string FilePath, string Sha1)>();
            foreach (var jar in jars)
            {
                var sha1 = await Task.Run(() =>
                {
                    using var fs = new FileStream(jar, FileMode.Open, FileAccess.Read, FileShare.Read);
                    return Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(fs));
                });
                hashes.Add((jar, sha1));
            }

            var updates = await ModrinthService.CheckUpdatesAsync(hashes, _managingVersion);
            SetBusy(false);

            if (updates.Count == 0)
            {
                SetStatus("所有 Mod 均为最新版本");
                ThemedMsg.Show("没有发现可更新的 Mod（仅能识别来自 Modrinth 的 Mod）。",
                    "检查完成", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var sb = new StringBuilder();
            sb.AppendLine($"发现 {updates.Count} 个可更新 Mod：");
            sb.AppendLine();
            foreach (var u in updates)
                sb.AppendLine($"· {Path.GetFileName(u.LocalFile)} → {u.NewVersion}");
            sb.AppendLine();
            sb.AppendLine("是否立即下载并替换？旧文件会备份到 mods\\backup 目录。");

            if (ThemedMsg.Show(sb.ToString(), "发现更新", MessageBoxButton.OKCancel, MessageBoxImage.Question)
                != MessageBoxResult.OK) return;

            var backupDir = Path.Combine(modsDir, "backup");
            Directory.CreateDirectory(backupDir);
            var ok = 0;
            var failed = 0;

            foreach (var u in updates)
            {
                try
                {
                    SetStatus($"正在更新 {Path.GetFileName(u.LocalFile)}…");
                    var bytes = await DownloadHttp.GetByteArrayAsync(u.DownloadUrl);
                    if (!string.IsNullOrWhiteSpace(u.NewSha1))
                    {
                        var actual = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(bytes));
                        if (!string.Equals(actual, u.NewSha1, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("哈希校验失败");
                    }

                    // 备份名带时间戳：重复检查更新不会覆盖上一轮备份
                    var backupName = $"{Path.GetFileNameWithoutExtension(u.LocalFile)}-{DateTime.Now:yyyyMMdd-HHmmss}.jar";
                    File.Move(u.LocalFile, Path.Combine(backupDir, backupName), true);
                    // 远端文件名必须清洗：去掉目录部分与非法字符，防止写到 mods 目录之外
                    var safeName = string.Join("_", Path.GetFileName(u.FileName ?? "")
                        .Split(Path.GetInvalidFileNameChars()));
                    if (string.IsNullOrWhiteSpace(safeName)) safeName = Path.GetFileName(u.LocalFile);
                    var target = Path.GetFullPath(Path.Combine(modsDir, safeName));
                    if (!target.StartsWith(Path.GetFullPath(modsDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                            StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("更新文件名非法");
                    // 若新文件名与原文件相同，就直接覆盖原路径
                    if (File.Exists(target)) File.Delete(target);
                    await File.WriteAllBytesAsync(target, bytes);
                    ok++;
                }
                catch { failed++; }
            }

            LoadVersionMods();
            SetStatus($"Mod 更新完成：成功 {ok} 个，失败 {failed} 个");
            ThemedMsg.Show($"更新完成。\n成功 {ok} 个，失败 {failed} 个。\n旧文件已备份到：\n{backupDir}",
                "更新结果", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            SetBusy(false);
            ThemedMsg.Show($"检查更新失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnOpenVersionSettings_Click(object sender, RoutedEventArgs e)    {
        var version = CmbLocalVersions.SelectedItem?.ToString();
        if (string.IsNullOrEmpty(version))
        {
            ThemedMsg.Show("请先选择一个版本", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _managingVersion = version;
        TxtVOverviewName.Text = version;
        _versionConfig = ConfigService.LoadVersion(_config.GamePath, version);
        CmbVersionIsolation.SelectedIndex = _versionConfig.IsVersionIsolated ? 0 : 1;
        SliderVSettingsRam.Value = Math.Min(_versionConfig.RamMb > 0 ? _versionConfig.RamMb : _config.GlobalRamMb, (int)SliderVSettingsRam.Maximum);
        TxtVJavaPath.Text = _versionConfig.JavaPath;
        TxtVOverviewDesc.Text = _versionConfig.Description;
        AppendPlaytimeToOverview(version);
        LoadVersionMods();
        ShowPage(Page_VersionSettings);
        SelectVersionTab("overview");
        _currentVersionTab = "overview";
        HighlightFilterText(VTabOverview, new[]
        {
            VTabOverview, VTabSettings, VTabMods, VTabResourcepack, VTabShader, VTabWorld, VTabServer
        });
        Dispatcher.BeginInvoke(new Action(() => SyncVersionTabPill(false)),
            System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void BtnBackFromVersionSettings_Click(object sender, RoutedEventArgs e) => ShowPage(Page_Launch);

    private void BtnRefreshLocalVersions_Click(object sender, RoutedEventArgs e) => _ = RefreshLocalVersionsAsync();

    private async Task RefreshLocalVersionsAsync()
    {
        await Dispatcher.InvokeAsync(() =>
        {
            var previous = CmbLocalVersions.SelectedItem?.ToString();
            _installedVersionsCache.Clear();
            _selectableVersions.Clear();
            CmbLocalVersions.Items.Clear();
            var allVersions = _launchService.GetLocalVersions();
            foreach (var v in allVersions) _installedVersionsCache.Add(v);
            // 仅展示可独立选择的版本：加载器依赖的原版目录不再重复出现在列表里
            var versions = _launchService.GetSelectableVersions();
            foreach (var v in versions)
            {
                CmbLocalVersions.Items.Add(v);
                _selectableVersions.Add(v);
            }
            if (!string.IsNullOrEmpty(previous) && CmbLocalVersions.Items.Contains(previous))
                CmbLocalVersions.SelectedItem = previous;

            RebuildModGameVersionFilter();
            UpdateVersionSelector();
            RefreshDashboard();
            SetStatus(versions.Length == 0
                ? "未找到本地版本，请到「下载」页安装一个版本"
                : $"已加载 {versions.Length} 个本地版本");
            foreach (var item in _allOnlineVersions)
                item.IsInstalled = _installedVersionsCache.Contains(item.Name)
                    || _installedVersionsCache.Any(c => c.EndsWith("-" + item.Name, StringComparison.OrdinalIgnoreCase));
        });
    }

    /// <summary>根据版本数量决定主页显示“版本文本”还是“版本下拉框”。</summary>
    private void UpdateVersionSelector()
    {
        var count = CmbLocalVersions.Items.Count;
        if (count == 0)
        {
            TxtSingleVersion.Text = "未找到版本";
            TxtSingleVersion.Visibility = Visibility.Visible;
            CmbLocalVersions.Visibility = Visibility.Collapsed;
            return;
        }
        if (count == 1)
        {
            CmbLocalVersions.SelectedIndex = 0;
            TxtSingleVersion.Text = CmbLocalVersions.Items[0]?.ToString() ?? "";
            TxtSingleVersion.Visibility = Visibility.Visible;
            CmbLocalVersions.Visibility = Visibility.Collapsed;
            return;
        }
        if (CmbLocalVersions.SelectedIndex < 0)
            CmbLocalVersions.SelectedIndex = 0;
        TxtSingleVersion.Visibility = Visibility.Collapsed;
        CmbLocalVersions.Visibility = Visibility.Visible;
    }

    // ===================== 下载：原版版本 =====================

    private void DownloadCategory_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        _currentSearchType = btn.Tag?.ToString() ?? "mod";

        var isVanilla = _currentSearchType == "vanilla";
        var isJava = _currentSearchType == "java";
        var isWorld = _currentSearchType == "world";
        var isCommunity = !isVanilla && !isJava && !isWorld;

        PanelVanilla.Visibility = isVanilla ? Visibility.Visible : Visibility.Collapsed;
        PanelMods.Visibility = isCommunity ? Visibility.Visible : Visibility.Collapsed;
        PanelJava.Visibility = isJava ? Visibility.Visible : Visibility.Collapsed;
        PanelWorld.Visibility = isWorld ? Visibility.Visible : Visibility.Collapsed;
        if (BtnImportModpack != null)
            BtnImportModpack.Visibility = _currentSearchType == "modpack" ? Visibility.Visible : Visibility.Collapsed;

        // 修复：切换分类时左侧按钮高亮不同步（原来始终停在“原版游戏”）
        HighlightFilterText(btn, new[] { DCatVanilla, DCatMod, DCatModpack, DCatResourcepack, DCatShader, DCatDatapack, DCatWorld, DCatJava });
        SlideVerticalPill(DCatPill, DCatPillTransform, btn, DCatHost);

        if (isJava)
        {
            LoadLocalJavaList();
            FadeInContent(PanelJava);
        }
        else if (isWorld)
        {
            LoadWorldList();
            FadeInContent(PanelWorld);
        }
        else if (isCommunity)
        {
            // 修复：进入社区分类后内容一片空白，改为自动加载热门/上次搜索
            LstModrinthResults.Items.Clear();
            TxtModResultCount.Text = "";
            // 自动识别当前游戏版本的加载器（Neo/Forge/Fabric），并把它放到筛选列表最上面
            if (string.IsNullOrEmpty(CurrentModGameVersion) && CmbLocalVersions.SelectedItem is string current)
                ReorderModLoadersForVersion(current);
            else
                ReorderModLoadersForVersion(CurrentModGameVersion);
            _ = LoadModrinthAsync();
            FadeInContent(PanelMods);
        }
        else
        {
            FadeInContent(PanelVanilla);
        }
    }

    // ===================== 下载：Java / 世界 =====================

    private void LoadLocalJavaList()
    {
        LstLocalJava.Items.Clear();
        var list = JavaLocator.FindAll();
        foreach (var path in list)
        {
            var dirName = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(path)) ?? "");
            LstLocalJava.Items.Add(new NamedPathItem
            {
                Name = string.IsNullOrWhiteSpace(dirName) ? "Java" : dirName,
                Path = path
            });
        }
        if (list.Count == 0)
        {
            LstLocalJava.Items.Add(new NamedPathItem
            {
                Name = "未检测到 Java",
                Path = "请点击上方「下载并配置 Java 21」"
            });
        }
    }

    private void BtnRefreshJava_Click(object sender, RoutedEventArgs e) => LoadLocalJavaList();

    private void BtnOpenJavaFolder_Click(object sender, RoutedEventArgs e)
    {
        var dir = Path.GetDirectoryName(JavaInstaller.DefaultJavaPath) is { } bin
            ? Path.GetDirectoryName(bin) ?? JavaInstaller.JavaDir
            : JavaInstaller.JavaDir;
        OpenFolder(dir);
    }

    private void LoadWorldList()
    {
        LstWorlds.Items.Clear();
        var saves = Path.Combine(_config.GamePath, "saves");
        if (!Directory.Exists(saves))
        {
            LstWorlds.Items.Add(new WorldItem { Name = "还没有世界存档", Summary = "可点击上方导入 ZIP 世界压缩包" });
            return;
        }
        try
        {
            foreach (var dir in Directory.GetDirectories(saves).OrderByDescending(Directory.GetLastWriteTime))
            {
                var folder = Path.GetFileName(dir);
                var info = SaveService.ReadWorldInfo(dir);
                var name = folder;
                var parts = new List<string>();
                if (info != null)
                {
                    if (!string.IsNullOrWhiteSpace(info.LevelName)) name = info.LevelName;
                    if (!string.IsNullOrWhiteSpace(info.VersionName)) parts.Add("版本 " + info.VersionName);
                    parts.Add(SaveService.GameTypeName(info.GameType));
                    if (info.Seed != 0) parts.Add("种子 " + info.Seed);
                }
                parts.Add(SaveService.FormatSize(SaveService.GetDirectorySize(dir)));
                parts.Add("修改于 " + Directory.GetLastWriteTime(dir).ToString("yyyy-MM-dd HH:mm"));
                LstWorlds.Items.Add(new WorldItem
                {
                    Name = string.Equals(name, folder, StringComparison.Ordinal) ? name : $"{name}（{folder}）",
                    Summary = string.Join(" · ", parts),
                    FolderPath = dir
                });
            }
            if (LstWorlds.Items.Count == 0)
                LstWorlds.Items.Add(new WorldItem { Name = "还没有世界存档", Summary = "可点击上方导入 ZIP 世界压缩包" });
        }
        catch (Exception ex)
        {
            ThemedMsg.Show($"读取世界列表失败：{ex.Message}", "提示",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnRefreshWorlds_Click(object sender, RoutedEventArgs e) => LoadWorldList();

    private void BtnOpenWorld_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string dir } && Directory.Exists(dir)) OpenFolder(dir);
    }

    private void BtnOpenSavesBackupFolder_Click(object sender, RoutedEventArgs e) =>
        OpenFolder(SaveService.GetBackupDir(_config.GamePath), createIfMissing: true);

    private void BtnBackupWorld_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string dir } || !Directory.Exists(dir)) return;
        try
        {
            SetStatus("正在备份世界存档…");
            var zip = SaveService.CreateBackup(dir, _config.GamePath);
            SetStatus($"世界已备份：{Path.GetFileName(zip)}");
            ThemedMsg.Show($"已备份到：\n{zip}", "备份成功",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ThemedMsg.Show($"备份失败：{ex.Message}", "错误",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnOpenSavesFolder_Click(object sender, RoutedEventArgs e) =>
        OpenFolder(Path.Combine(_config.GamePath, "saves"), createIfMissing: true);

    private void BtnImportWorld_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择世界压缩包",
            Filter = "世界压缩包|*.zip|所有文件|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;

        var saves = Path.Combine(_config.GamePath, "saves");
        var temp = Path.Combine(Path.GetTempPath(), "SGCL_world_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(saves);
            Directory.CreateDirectory(temp);
            System.IO.Compression.ZipFile.ExtractToDirectory(dlg.FileName, temp);

            // 压缩包内可能多包一层文件夹，找到含 level.dat 的目录
            var worldRoot = FindWorldRoot(temp);
            if (worldRoot == null)
            {
                ThemedMsg.Show("这个压缩包里没有找到 level.dat，可能不是有效的世界存档。", "导入失败",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var baseName = Path.GetFileNameWithoutExtension(dlg.FileName);
            if (string.IsNullOrWhiteSpace(baseName)) baseName = "导入的世界";
            var target = Path.Combine(saves, baseName);
            int i = 2;
            while (Directory.Exists(target))
                target = Path.Combine(saves, $"{baseName} ({i++})");

            Directory.Move(worldRoot, target);
            LoadWorldList();
            SetStatus($"世界已导入：{Path.GetFileName(target)}");
            ThemedMsg.Show($"世界已导入到：\n{target}", "导入成功",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ThemedMsg.Show($"导入世界失败：{ex.Message}", "错误",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
        }
    }

    /// <summary>在解压目录中寻找包含 level.dat 的世界根目录（最多向下两层）。</summary>
    private static string? FindWorldRoot(string dir, int depth = 0)
    {
        if (File.Exists(Path.Combine(dir, "level.dat"))) return dir;
        if (depth >= 2) return null;
        foreach (var sub in Directory.GetDirectories(dir))
        {
            var found = FindWorldRoot(sub, depth + 1);
            if (found != null) return found;
        }
        return null;
    }

    // ===================== 整合包导入 =====================

    /// <summary>
    /// 导入整合包：.mrpack（Modrinth）或带 manifest.json 的 .zip。
    /// 会在 versions 下创建独立版本目录，解压 overrides 并下载 index 中的文件。
    /// </summary>
    private async void BtnImportModpack_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择整合包文件",
            Filter = "整合包|*.mrpack;*.zip|所有文件|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;

        var temp = Path.Combine(Path.GetTempPath(), "SGCL_pack_" + Guid.NewGuid().ToString("N"));
        string? createdPackDir = null;
        try
        {
            SetStatus("正在解析整合包...");
            SetBusy(true);
            Directory.CreateDirectory(temp);
            System.IO.Compression.ZipFile.ExtractToDirectory(dlg.FileName, temp);

            var versionsDir = Path.Combine(_config.GamePath, "versions");
            var packName = Path.GetFileNameWithoutExtension(dlg.FileName);
            string? baseVersion = null;
            var files = new List<(string Path, string Url, string Sha1)>();

            var mrIndex = Path.Combine(temp, "modrinth.index.json");
            var cfManifest = Path.Combine(temp, "manifest.json");
            if (File.Exists(mrIndex))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(mrIndex));
                var root = doc.RootElement;
                if (root.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(n.GetString()))
                    packName = n.GetString()!;
                if (root.TryGetProperty("dependencies", out var deps)
                    && deps.TryGetProperty("minecraft", out var mc))
                    baseVersion = mc.GetString();

                if (root.TryGetProperty("files", out var fs) && fs.ValueKind == JsonValueKind.Array)
                {
                    foreach (var f in fs.EnumerateArray())
                    {
                        // 仅客户端不支持的资源跳过
                        if (f.TryGetProperty("env", out var env)
                            && env.TryGetProperty("client", out var cl)
                            && string.Equals(cl.GetString(), "unsupported", StringComparison.OrdinalIgnoreCase))
                            continue;

                        var rel = f.TryGetProperty("path", out var pe) ? pe.GetString() : null;
                        var url = f.TryGetProperty("downloads", out var ds) && ds.ValueKind == JsonValueKind.Array
                            ? ds.EnumerateArray().Select(x => x.GetString())
                                .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))
                            : null;
                        if (!string.IsNullOrWhiteSpace(rel) && !string.IsNullOrWhiteSpace(url))
                        {
                            // Modrinth 索引自带 sha1，下载后校验，避免载入被篡改的 jar
                            var sha1 = f.TryGetProperty("hashes", out var hs)
                                       && hs.ValueKind == JsonValueKind.Object
                                       && hs.TryGetProperty("sha1", out var h1)
                                ? h1.GetString() ?? ""
                                : "";
                            files.Add((rel!, url!, sha1));
                        }
                    }
                }
            }
            else if (File.Exists(cfManifest))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(cfManifest));
                var root = doc.RootElement;
                if (root.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String)
                    packName = n.GetString() ?? packName;
                if (root.TryGetProperty("minecraft", out var mc)
                    && mc.TryGetProperty("version", out var v))
                    baseVersion = v.GetString();
            }
            else
            {
                ThemedMsg.Show("这个压缩包不是可识别的整合包（缺少 modrinth.index.json 或 manifest.json）。",
                    "导入失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (string.IsNullOrWhiteSpace(baseVersion)
                || !Directory.Exists(Path.Combine(versionsDir, baseVersion)))
            {
                ThemedMsg.Show(
                    $"整合包需要的基础版本「{baseVersion ?? "未知"}」尚未安装。\n\n" +
                    $"请先在「下载 → 原版游戏」安装 {baseVersion}，再回来导入整合包。",
                    "缺少基础版本", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var safeName = SanitizeName(packName);
            // 导入前先确认：创建的是独立版本目录，会占用额外磁盘空间
            var confirm = ThemedMsg.Show(
                $"整合包：{packName}\n基础版本：{baseVersion}\n待下载文件：{files.Count} 个\n\n" +
                $"将新建独立版本「{safeName}」并导入配置与 Mod，是否继续？",
                "确认导入整合包", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.OK) return;

            // 先读取解析基础版本 json，失败就中止：避免先建目录后失败留下「幽灵版本」
            var baseJson = Path.Combine(versionsDir, baseVersion, baseVersion + ".json");
            if (!File.Exists(baseJson))
            {
                ThemedMsg.Show($"基础版本「{baseVersion}」缺少版本 json（常见于 Forge 安装中断），请先重新下载该版本。",
                    "导入失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(baseJson))
                       as System.Text.Json.Nodes.JsonObject;
            if (node == null)
            {
                ThemedMsg.Show($"基础版本「{baseVersion}」的 json 无法解析，请先重新下载该版本。",
                    "导入失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var target = Path.Combine(versionsDir, safeName);
            int index = 2;
            while (Directory.Exists(target))
                target = Path.Combine(versionsDir, $"{safeName} ({index++})");
            var newName = Path.GetFileName(target);
            Directory.CreateDirectory(target);
            createdPackDir = target;

            // 复制基础版本的 json / jar，并改成新版本名
            node["id"] = newName;
            File.WriteAllText(Path.Combine(target, newName + ".json"), node.ToJsonString());

            var baseJar = Path.Combine(versionsDir, baseVersion, baseVersion + ".jar");
            if (File.Exists(baseJar))
                File.Copy(baseJar, Path.Combine(target, newName + ".jar"), true);

            // 解压 overrides
            foreach (var dirName in ModpackOverrideDirs)
            {
                var src = Path.Combine(temp, dirName);
                if (Directory.Exists(src)) CopyDirectory(src, target);
            }

            // 下载 index 中列出的文件
            var failedDownloads = 0;
            if (files.Count > 0)
            {
                var http = DownloadHttp;
                // targetRoot 对每个文件都相同，提到循环外避免重复 GetFullPath 与字符串拼接
                var targetRoot = Path.GetFullPath(target).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                int done = 0;
                foreach (var (rel, url, sha1) in files)
                {
                    SetStatus($"正在下载整合包文件 {done + 1}/{files.Count}：{rel}");
                    var dest = Path.GetFullPath(Path.Combine(target, rel.Replace('/', Path.DirectorySeparatorChar)));
                    if (!dest.StartsWith(targetRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        // 路径穿越条目：计入失败数，避免缺文件还提示「导入成功」
                        failedDownloads++;
                        continue;
                    }
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                        // 不切线程：循环里还要更新进度状态与列表，必须留在 UI 线程
                        var bytes = await http.GetByteArrayAsync(url);

                        // 有官方哈希时先校验再落盘，避免把被替换的文件写进实例
                        if (!string.IsNullOrWhiteSpace(sha1))
                        {
                            var actual = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(bytes));
                            if (!string.Equals(actual, sha1, StringComparison.OrdinalIgnoreCase))
                            {
                                failedDownloads++;
                                continue;
                            }
                        }

                        await File.WriteAllBytesAsync(dest, bytes);
                        done++;
                    }
                    catch { failedDownloads++; /* 单个文件失败不中断整体导入，最后统一提示 */ }
                }
            }

            // 整合包默认开启版本隔离，模组/mod 配置都留在该版本目录
            ConfigService.SaveVersion(_config.GamePath, newName, new VersionConfig
            {
                IsVersionIsolated = true,
                Description = "整合包：" + packName
            });

            await RefreshLocalVersionsAsync();
            CmbLocalVersions.SelectedItem = newName;
            SetStatus($"整合包已导入：{newName}");
            var warning = failedDownloads > 0 ? $"\n\n注意：有 {failedDownloads} 个文件下载失败，启动前可能需要重新导入。" : "";
            ThemedMsg.Show($"整合包「{packName}」已导入为新版本：\n{newName}\n\n可直接在主页选择该版本启动。{warning}",
                failedDownloads > 0 ? "导入完成（有警告）" : "导入成功", MessageBoxButton.OK,
                failedDownloads > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            // 导入失败：清掉建了一半的版本目录，不留打不开的幽灵版本
            if (createdPackDir != null)
                try { Directory.Delete(createdPackDir, true); } catch { }
            ThemedMsg.Show($"导入整合包失败：{ex.Message}", "错误",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false);
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
        }
    }

    private static string SanitizeName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        name = name.Trim();
        return string.IsNullOrWhiteSpace(name) ? "整合包" : name;
    }

    private static void CopyDirectory(string src, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var file in Directory.GetFiles(src))
            File.Copy(file, Path.Combine(dest, Path.GetFileName(file)), true);
        foreach (var dir in Directory.GetDirectories(src))
            CopyDirectory(dir, Path.Combine(dest, Path.GetFileName(dir)));
    }

    private async void BtnSearchVanilla_Click(object sender, RoutedEventArgs e)
    {
        if (_allOnlineVersions.Count == 0)
            await LoadOnlineVersionsAsync();
        else
            ApplyOnlineVersionFilter();
    }

    private void FilterVanillaType_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        _currentVanillaFilter = btn.Tag?.ToString() ?? "all";
        // 只切换文字颜色，背景交给滑动的胶囊，避免选中按钮自己的背景和胶囊重叠
        HighlightFilterText(btn, new[] { VFilterAll, VFilterRelease, VFilterSnapshot, VFilterOld, VFilterApril });
        AnimateVanillaFilterPill(btn);
        ApplyOnlineVersionFilter();
    }

    private async Task LoadOnlineVersionsAsync(bool force = false)
    {
        if (_onlineLoading) return;
        if (!force && _allOnlineVersions.Count > 0 && LstOnlineVersions.Items.Count > 0) return;
        _onlineLoading = true;
        BtnSearchVanilla.IsEnabled = false;
        try
        {
            // 使用界面当前选择的下载源/路径（无需先保存）
            var src = (CmbDownloadSource.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "official";
            var path = string.IsNullOrWhiteSpace(TxtGlobalGamePath.Text) ? _config.GamePath : TxtGlobalGamePath.Text.Trim();
            _launchService.Configure(path, src, (int)SliderThreads.Value);

            SetStatus("正在获取在线版本列表...");
            LstOnlineVersions.Items.Clear();
            DownloadBusyLoader.Visibility = Visibility.Visible;
            var versions = await _launchService.GetOnlineVersionsAsync();
            _allOnlineVersions.Clear();
            var loaderKeywords = new[] { "forge", "fabric", "neoforge", "quilt", "lite" };
            foreach (var v in versions)
            {
                // 下载页原版游戏列表：过滤掉加载器版本（如 fabric-loader-xxx-1.20.1），
                // 原版列表只显示纯游戏版本。
                var vname = v.Name ?? "";
                if (loaderKeywords.Any(k => vname.ToLowerInvariant().Contains(k)))
                    continue;
                // 已安装判断：纯版本名可能对应带加载器后缀的真实目录（如 26.4.1 → fabric-loader-0.20.1-26.4.1）
                var installed = _installedVersionsCache.Contains(vname)
                    || _installedVersionsCache.Any(c => c.EndsWith("-" + vname, StringComparison.OrdinalIgnoreCase));
                _allOnlineVersions.Add(new OnlineVersionItem
                {
                    Name = vname,
                    Type = v.Type ?? "",
                    IsInstalled = installed
                });
            }
            ApplyOnlineVersionFilter();
            if (_allOnlineVersions.Count == 0)
            {
                LstOnlineVersions.Items.Add(new OnlineVersionItem
                {
                    Name = "⚠ 没有可用的在线版本",
                    Type = "请检查网络，或在「设置 → 下载设置」切换为 BMCLAPI 镜像后重试",
                    IsInstalled = false
                });
                SetStatus("在线版本列表为空");
            }
            else
            {
                SetStatus($"已获取 {_allOnlineVersions.Count} 个可用版本");
            }
        }
        catch (Exception ex)
        {
            SetStatus("获取在线版本失败");
            LstOnlineVersions.Items.Clear();
            LstOnlineVersions.Items.Add(new OnlineVersionItem
            {
                Name = "⚠ 加载失败，请检查网络或切换下载源后点击「搜索」重试",
                Type = ex.Message,
                IsInstalled = false
            });
        }
        finally
        {
            DownloadBusyLoader.Visibility = Visibility.Collapsed;
            BtnSearchVanilla.IsEnabled = true;
            _onlineLoading = false;
            // 恢复服务根目录为已保存配置：界面上未保存的输入框不能与其它逻辑分叉
            _launchService.Configure(_config.GamePath, _config.DownloadSource, _config.MaxDownloadThreads);
        }
    }

    private void BtnClearVanillaSearch_Click(object sender, RoutedEventArgs e)
    {
        TxtVanillaSearch.Clear();
        ApplyOnlineVersionFilter();
        TxtVanillaSearch.Focus();
    }

    private void ApplyOnlineVersionFilter()
    {
        LstOnlineVersions.Items.Clear();
        var keyword = TxtVanillaSearch?.Text?.Trim() ?? "";

        IEnumerable<OnlineVersionItem> query = _allOnlineVersions;
        query = _currentVanillaFilter switch
        {
            "release" => query.Where(v => v.Type == "release"),
            "snapshot" => query.Where(v => v.Type == "snapshot"),
            "old" => query.Where(v => v.Type is "old_alpha" or "old_beta"),
            "april" => query.Where(v => AprilFoolsVersions.Contains(v.Name)),
            _ => query
        };
        if (!string.IsNullOrEmpty(keyword))
            query = query.Where(v => !string.IsNullOrEmpty(v.Name)
                                     && v.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase));

        var filtered = query.ToList();
        foreach (var v in filtered)
            LstOnlineVersions.Items.Add(v);
        if (filtered.Count == 0 && _allOnlineVersions.Count > 0)
        {
            LstOnlineVersions.Items.Add(new OnlineVersionItem
            {
                Name = "⚠ 没有符合当前条件的版本",
                Type = "可清空搜索词或切换版本类型"
            });
        }
    }

    private async void BtnDownloadSpecificGame_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string ver) return;
        if (ver.StartsWith("⚠")) return;

        // 与 PCL 一致：先弹出下载选项窗口（目录 / 加载器 / 下载源），确认后再下载
        var src = (CmbDownloadSource.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "official";
        var defaultDir = string.IsNullOrWhiteSpace(TxtGlobalGamePath.Text) ? _config.GamePath : TxtGlobalGamePath.Text.Trim();
        // 新下载尽量放到容量最大的非 C 盘（用户仍可在弹窗里改目录）
        defaultDir = ConfigService.PreferNonSystemDrive(defaultDir);

        var dialog = new DownloadVersionDialog(this, ver, defaultDir, src, (int)SliderThreads.Value,
            _launchService, string.IsNullOrWhiteSpace(TxtGlobalJavaPath.Text) ? _config.JavaPath : TxtGlobalJavaPath.Text.Trim());
        var ok = dialog.ShowDialog() == true;
        if (!ok || !dialog.Completed) return;

        try
        {
            // 如果安装到了新目录，则把启动器切换到该目录，保证新版本能出现在列表里
            var installedDir = dialog.InstallDir;
            if (!string.Equals(Path.GetFullPath(installedDir), Path.GetFullPath(_config.GamePath), StringComparison.OrdinalIgnoreCase))
            {
                _config.GamePath = installedDir;
                TxtGlobalGamePath.Text = installedDir;
                ConfigService.SaveGlobal(_config);
                _launchService.Configure(_config.GamePath, _config.DownloadSource, _config.MaxDownloadThreads);
            }

            SetStatus($"安装完成：{dialog.InstalledVersionName}");
            await RefreshLocalVersionsAsync();
            if (_allOnlineVersions.Count > 0) ApplyOnlineVersionFilter();
        }
        catch (Exception ex)
        {
            ThemedMsg.Show($"刷新版本列表失败：{ex.Message}", "提示",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void LaunchService_FileProgressChanged(object? sender, InstallerProgressChangedEventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            if (e.TotalTasks > 0)
            {
                SetProgress(e.ProgressedTasks, e.TotalTasks);
                SetStatus($"正在下载：{e.Name}（{e.ProgressedTasks}/{e.TotalTasks}）");
            }
            else
            {
                SetBusy(true);
                SetStatus($"正在下载：{e.Name}");
            }
        });
    }

    // ===================== 下载：Modrinth =====================

    private async void BtnSearchModrinth_Click(object sender, RoutedEventArgs e) => await LoadModrinthAsync();

    private string CurrentModSort =>
        (CmbModSort.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "relevance";

    private string CurrentModGameVersion =>
        (CmbModGameVersion.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "";

    private string CurrentModLoader =>
        (CmbModLoader.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "";

    /// <summary>加载 Modrinth 列表：空关键词时拉取热门，有词时按词搜索；从头开始分页。</summary>
    private async Task LoadModrinthAsync()
    {
        if (_modLoading) return;
        var rawQuery = TxtSearchQuery.Text.Trim();
        // Modrinth 不索引中文：把常见中文词映射成英文，提高命中率
        var query = ModSearchAliases.BuildQuery(rawQuery);
        _lastModQuery = query;
        _modOffset = 0;
        _modTotalHits = 0;

        try
        {
            _modLoading = true;
            BtnSearchMods.IsEnabled = false;
            TxtLoadMoreHint.Visibility = Visibility.Collapsed;
            LstModrinthResults.Items.Clear();
            TxtModResultCount.Text = string.IsNullOrEmpty(rawQuery) ? "正在加载热门内容..." : $"正在搜索「{rawQuery}」...";
            SetStatus(string.IsNullOrEmpty(rawQuery) ? "正在加载热门内容..." : $"正在搜索 {rawQuery}...");
            ModBusyLoader.Visibility = Visibility.Visible;

            var result = await ModrinthService.SearchAsync(
                query, _currentSearchType, 0, CurrentModSort, 30, CurrentModGameVersion, CurrentModLoader);

            // 严格筛选无结果时自动放宽：避免“明明有模组却列表空白”
            bool relaxed = false;
            if (result.Items.Count == 0
                && (!string.IsNullOrEmpty(CurrentModGameVersion) || !string.IsNullOrEmpty(CurrentModLoader)))
            {
                var loose = await ModrinthService.SearchAsync(
                    query, _currentSearchType, 0, CurrentModSort, 30, "", "");
                if (loose.Items.Count > 0)
                {
                    result = loose;
                    relaxed = true;
                }
            }

            _modTotalHits = result.TotalHits;
            _modOffset = result.Items.Count;

            foreach (var item in result.Items)
                LstModrinthResults.Items.Add(item);

            // 列表淡入，避免结果“瞬间砸出来”
            LstModrinthResults.Opacity = 0;
            LstModrinthResults.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1,
                TimeSpan.FromMilliseconds(240))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });

            if (result.Items.Count == 0)
                LstModrinthResults.Items.Add(new ProjectItem { Title = "未找到相关结果", Description = "换个关键词、游戏版本或加载器筛选试试" });

            UpdateModResultCount();
            if (relaxed && !string.IsNullOrEmpty(TxtModResultCount.Text))
                TxtModResultCount.Text += "（严格筛选无结果，已自动放宽版本/加载器）";
            SetStatus($"共 {result.Items.Count} 项");
        }
        catch (Exception ex)
        {
            TxtModResultCount.Text = "";
            ThemedMsg.Show($"加载失败：{ex.Message}\n\n请检查网络连接后重试。", "错误",
                MessageBoxButton.OK, MessageBoxImage.Error);
            SetStatus("加载失败");
        }
        finally
        {
            _modLoading = false;
            BtnSearchMods.IsEnabled = true;
            ModBusyLoader.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>加载下一页并追加到列表（滚动到底自动触发，silent 为真时失败不弹窗）。</summary>
    private async Task LoadMoreModrinthAsync(bool silent = false)
    {
        if (_modLoading) return;
        try
        {
            _modLoading = true;
            BtnSearchMods.IsEnabled = false;
            TxtLoadMoreHint.Visibility = Visibility.Collapsed;
            ModBusyLoader.Visibility = Visibility.Visible;
            TxtModResultCount.Text = "正在加载更多...";

            var result = await ModrinthService.SearchAsync(
                _lastModQuery, _currentSearchType, _modOffset, CurrentModSort, 30,
                CurrentModGameVersion, CurrentModLoader);

            _modTotalHits = result.TotalHits;
            _modOffset += result.Items.Count;
            foreach (var item in result.Items)
                LstModrinthResults.Items.Add(item);

            UpdateModResultCount();
            SetStatus($"已加载 {_modOffset} 项");
        }
        catch (Exception ex)
        {
            UpdateModResultCount();
            if (!silent)
                ThemedMsg.Show($"加载更多失败：{ex.Message}", "错误",
                    MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _modLoading = false;
            BtnSearchMods.IsEnabled = true;
            ModBusyLoader.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateModResultCount()
    {
        var shown = Math.Max(0, _modOffset);
        TxtModResultCount.Text = _modTotalHits > 0
            ? $"已显示 {shown} / {_modTotalHits} 项"
            : shown > 0 ? $"已显示 {shown} 项" : "";
        // 还有下一页时给出提示；真正加载由滚动到底自动触发
        TxtLoadMoreHint.Visibility = shown > 0 && shown < _modTotalHits
            ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>模组/整合包/光影列表滚动到接近底部时自动加载下一页。</summary>
    private void LstModrinthResults_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is not ScrollViewer sv) return;
        if (!LstModrinthResults.IsVisible) return;
        if (_modLoading || sv.ExtentHeight <= 0) return;
        if (_modOffset <= 0 || _modOffset >= _modTotalHits) return;
        // 只有用户向下滚动才续页，避免列表刚填充、尚未测量出真实高度时连锁触发
        if (e.VerticalChange <= 0 || sv.ScrollableHeight <= 0) return;
        if (sv.VerticalOffset + sv.ViewportHeight < sv.ExtentHeight - 160) return;
        _ = LoadMoreModrinthAsync(silent: true);
    }

    private void CmbModSort_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        _config.ModSort = CurrentModSort;
        ConfigService.SaveGlobal(_config);
        if (_currentSearchType is not ("vanilla" or "java" or "world"))
            _ = LoadModrinthAsync();
    }

    private void CmbModFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _rebuildingModFilters) return;
        if (_currentSearchType is "vanilla" or "java" or "world") return;
        if (ReferenceEquals(sender, CmbModGameVersion))
            ReorderModLoadersForVersion(CurrentModGameVersion);
        _ = LoadModrinthAsync();
    }

    private bool _rebuildingModFilters;
    private string _detectedLoader = "";

    private static string DetectLoader(string version)
    {
        var n = (version ?? "").ToLowerInvariant();
        if (n.Contains("neoforge")) return "neoforge";
        if (n.Contains("forge")) return "forge";
        if (n.Contains("quilt")) return "quilt";
        if (n.Contains("fabric")) return "fabric";
        return "";
    }

    private static string LoaderDisplayName(string tag) => tag switch
    {
        "neoforge" => "NeoForge",
        "forge" => "Forge",
        "fabric" => "Fabric",
        "quilt" => "Quilt",
        _ => "原版"
    };

    /// <summary>按所选游戏版本自动识别加载器，并把对应加载器放到筛选列表最上面并选中。</summary>
    private void ReorderModLoadersForVersion(string versionTag)
    {
        if (CmbModLoader is null) return;
        var detected = string.IsNullOrEmpty(versionTag)
            ? DetectLoader(_selectableVersions.OrderByDescending(v => v, StringComparer.OrdinalIgnoreCase).FirstOrDefault() ?? "")
            : DetectLoader(versionTag);
        if (string.IsNullOrEmpty(detected)) return;
        _detectedLoader = detected;

        _rebuildingModFilters = true;
        try
        {
            var options = new List<(string Tag, string Name)> { (detected, LoaderDisplayName(detected)) };
            foreach (var (tag, name) in new[]
                     {
                         ("", "全部加载器"), ("forge", "Forge"), ("neoforge", "NeoForge"),
                         ("fabric", "Fabric"), ("quilt", "Quilt")
                     })
            {
                if (tag != detected) options.Add((tag, name));
            }

            CmbModLoader.Items.Clear();
            foreach (var (tag, name) in options)
                CmbModLoader.Items.Add(new ComboBoxItem { Content = name, Tag = tag });
            CmbModLoader.SelectedIndex = 0; // 默认选中刚识别出的加载器
        }
        finally
        {
            _rebuildingModFilters = false;
        }
    }

    /// <summary>把本地已安装版本填进“游戏版本”筛选下拉框（保留原选中项）。</summary>
    private void RebuildModGameVersionFilter()
    {
        if (CmbModGameVersion is null) return;
        var previous = CurrentModGameVersion;
        CmbModGameVersion.Items.Clear();
        CmbModGameVersion.Items.Add(new ComboBoxItem { Content = "全部版本", Tag = "" });

        foreach (var v in _selectableVersions.OrderByDescending(v => v, StringComparer.OrdinalIgnoreCase))
        {
            var loader = DetectLoader(v);
            var label = loader.Length == 0 ? v : $"{v}（{LoaderDisplayName(loader)}）";
            CmbModGameVersion.Items.Add(new ComboBoxItem { Content = label, Tag = v });
        }

        foreach (var item in CmbModGameVersion.Items.OfType<ComboBoxItem>())
        {
            if ((item.Tag?.ToString() ?? "") == previous)
            {
                CmbModGameVersion.SelectedItem = item;
                return;
            }
        }
        CmbModGameVersion.SelectedIndex = 0;
    }

    private void LstModrinthResults_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (LstModrinthResults.SelectedItem is ProjectItem item && !string.IsNullOrEmpty(item.Id))
            _ = LoadModDetailAsync(item);
    }

    private async Task LoadModDetailAsync(ProjectItem item)
    {
        try
        {
            ShowPage(Page_ModDetail);
            TxtDetailTitle.Text = item.Title;
            TxtDetailName.Text = item.Title;
            TxtDetailDesc.Text = item.Description;
            ImgDetailIcon.Source = null;
            if (!string.IsNullOrWhiteSpace(item.IconUrl))
                LoadIconAsync(ImgDetailIcon, item.IconUrl, 64);
            LstDetailVersions.Items.Clear();
            DetailBusyLoader.Visibility = Visibility.Visible;
            // 目标版本下拉：决定文件最终保存到哪个版本的 mods 目录
            PopulateTargetVersionCombo();
            // 按当前分类给出默认保存位置，用户可在此页自行修改
            TxtModDownloadDir.Text = ResolveModDownloadDir(_currentSearchType);

            var files = await ModrinthService.GetVersionsAsync(item.Id);
            // 智能排序：优先匹配目标版本及其实际加载器，不再无条件偏向 Fabric。
            var targetVersion = SelectedTargetVersion;
            var preferredLoader = CurrentModLoader;
            if (string.IsNullOrEmpty(preferredLoader)) preferredLoader = DetectLoader(targetVersion);
            var ordered = files
                .Select(f =>
                {
                    int score = 0;
                    foreach (var v in _installedVersionsCache)
                        if (f.GameVersion.Split(',').Any(g => g.Trim().Equals(v, StringComparison.OrdinalIgnoreCase))) score += 100;
                    if (!string.IsNullOrEmpty(preferredLoader)
                        && f.LoaderName.IndexOf(preferredLoader, StringComparison.OrdinalIgnoreCase) >= 0) score += 60;
                    f.PriorityScore = score;
                    return f;
                })
                .OrderByDescending(f => f.PriorityScore)
                .ToList();

            var groups = ordered.GroupBy(f => f.LoaderName)
                .Select(g => new ModLoaderGroup { LoaderName = g.Key, Files = g.ToList() })
                .ToList();
            foreach (var g in groups)
                LstDetailVersions.Items.Add(g);

            if (groups.Count == 0)
                LstDetailVersions.Items.Add(new ModLoaderGroup
                {
                    LoaderName = "该项目没有可下载的文件",
                    Files = new List<ModFileItemDetail>()
                });

            DetailBusyLoader.Visibility = Visibility.Collapsed;
            SetStatus($"已加载 {ordered.Count} 个文件");
        }
        catch (Exception ex)
        {
            ThemedMsg.Show($"加载详情失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            DetailBusyLoader.Visibility = Visibility.Collapsed;
        }
    }

    private void BtnBackToDownload_Click(object sender, RoutedEventArgs e) => ShowPage(Page_Download);

    private async void BtnDownloadModFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is ModFileItemDetail file)
        {
            if (string.IsNullOrWhiteSpace(file.DownloadUrl))
            {
                ThemedMsg.Show("该文件缺少下载地址，无法下载", "提示",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // 目标版本：优先使用详情页选择的目标版本，否则用正在管理的版本
            var targetVersion = SelectedTargetVersion;
            if (targetVersion.StartsWith("（")) targetVersion = "";

            // 兼容性检查
            var selected = targetVersion;
            if (!string.IsNullOrEmpty(selected) && !string.IsNullOrEmpty(file.GameVersion)
                && file.GameVersion != "All Versions")
            {
                bool ok = file.GameVersion.Split(',')
                    .Any(v => v.Trim().Equals(selected, StringComparison.OrdinalIgnoreCase)
                              || v.Trim().Contains(selected) || selected.Contains(v.Trim()));
                if (!ok)
                {
                    var r = ThemedMsg.Show(
                        $"该文件支持版本：{file.GameVersion}\n目标版本：{selected}\n可能不兼容，仍要下载吗？",
                        "兼容性提示", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                    if (r != MessageBoxResult.Yes) return;
                }
            }

            // 保存位置：使用详情页中用户确认/修改的目录
            var modsDir = TxtModDownloadDir.Text.Trim();
            if (string.IsNullOrWhiteSpace(modsDir))
                modsDir = ResolveModDownloadDir(_currentSearchType);

            try
            {
                SetStatus($"正在下载 {file.FileName}...");
                SetBusy(true);
                Directory.CreateDirectory(modsDir);

                // 从 URL 路径取文件名，同时清理非法字符与查询参数。
                string fileName;
                try { fileName = Uri.UnescapeDataString(Path.GetFileName(new Uri(file.DownloadUrl).AbsolutePath)); }
                catch { fileName = file.FileName; }
                if (string.IsNullOrWhiteSpace(fileName)) fileName = file.FileName;
                foreach (var c in Path.GetInvalidFileNameChars()) fileName = fileName.Replace(c, '_');

                var dest = Path.Combine(modsDir, fileName);
                if (File.Exists(dest))
                {
                    var overwrite = ThemedMsg.Show($"文件已存在：\n{fileName}\n\n是否覆盖？",
                        "确认覆盖", MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (overwrite != MessageBoxResult.Yes) return;
                }
                // 进度回调在后台线程触发，更新 WPF 控件必须切回 UI 线程
                await DownloadFileAsync(file.DownloadUrl, dest, (downloaded, total) =>
                {
                    if (total <= 0) return;
                    Dispatcher.Invoke(() =>
                    {
                        SetProgress(downloaded, total);
                        SetStatus($"正在下载 {fileName}：{downloaded / 1024.0 / 1024.0:F1} / {total / 1024.0 / 1024.0:F1} MB");
                    });
                });

                SetStatus($"下载完成：{fileName}");
                if (!string.IsNullOrEmpty(_managingVersion)) LoadVersionMods();
            }
            catch (Exception ex)
            {
                ThemedMsg.Show($"下载失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                SetStatus("下载失败");
            }
            finally
            {
                SetBusy(false);
            }
        }
    }

    // ===================== 下载位置 =====================

    /// <summary>模组详情页选择的目标版本（决定保存到哪个版本的 mods）。</summary>
    private string SelectedTargetVersion
    {
        get
        {
            if (CmbTargetVersion?.SelectedItem is string s && !s.StartsWith("（"))
                return s;
            return !string.IsNullOrEmpty(_managingVersion)
                ? _managingVersion
                : CmbLocalVersions.SelectedItem?.ToString() ?? "";
        }
    }

    private void PopulateTargetVersionCombo()
    {
        if (CmbTargetVersion is null) return;
        CmbTargetVersion.Items.Clear();
        foreach (var v in _selectableVersions.OrderByDescending(v => v, StringComparer.OrdinalIgnoreCase))
            CmbTargetVersion.Items.Add(v);

        if (CmbTargetVersion.Items.Count == 0)
        {
            CmbTargetVersion.Items.Add("（暂无本地版本）");
            CmbTargetVersion.SelectedIndex = 0;
            return;
        }

        var want = !string.IsNullOrEmpty(_managingVersion)
            ? _managingVersion
            : CmbLocalVersions.SelectedItem?.ToString();
        if (want != null && CmbTargetVersion.Items.Contains(want))
            CmbTargetVersion.SelectedItem = want;
        else
            CmbTargetVersion.SelectedIndex = 0;
    }

    private void CmbTargetVersion_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        if (Page_ModDetail.Visibility == Visibility.Visible)
            TxtModDownloadDir.Text = ResolveModDownloadDir(_currentSearchType);
    }

    /// <summary>
    /// 模组卡片右侧「下载」按钮：弹窗选择已下载游戏版本 → 确定后下载对应版本模组。
    /// 没有任何本地版本时提示先去下载游戏。
    /// </summary>
    private async void BtnDownloadMod_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string projectId || string.IsNullOrWhiteSpace(projectId))
            return;

        // 1) 检查是否有已下载的游戏版本
        var localVersions = CmbLocalVersions.Items.Cast<object>().Select(x => x?.ToString() ?? "").Where(x => x.Length > 0).ToList();
        if (localVersions.Count == 0)
        {
            var r = ThemedMsg.Show(
                "你还没有下载任何游戏版本。\n\n请先到「下载」页下载一个游戏版本，再来下载模组。",
                "需要先下载游戏", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // 2) 弹窗：选择目标游戏版本
        var version = PromptSelectVersion(localVersions);
        if (version is null) return; // 用户取消

        // 3) 从 Modrinth 拉该模组的所有版本文件
        List<ModFileItemDetail> files;
        try
        {
            SetStatus($"正在获取模组版本列表…");
            files = await ModrinthService.GetVersionsAsync(projectId);
        }
        catch (Exception ex)
        {
            ThemedMsg.Show($"获取模组版本失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        if (files.Count == 0)
        {
            ThemedMsg.Show("该模组没有可用的版本文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // 4) 自动识别该版本的加载器（forge/fabric/...），筛选兼容文件
        var detectedLoader = _launchService.DetectLoader(version);
        SetStatus($"检测到加载器：{(string.IsNullOrEmpty(detectedLoader) ? "原版（无加载器）" : detectedLoader)}");

        var matched = files.FirstOrDefault(f =>
        {
            var gameVerOk = f.GameVersion.Split(',').Any(v => v.Trim().Equals(version, StringComparison.OrdinalIgnoreCase));
            if (!gameVerOk) return false;
            // 有加载器时：优先匹配同加载器的文件；没有加载器（原版）：选通用文件
            if (!string.IsNullOrEmpty(detectedLoader))
                return f.LoaderName.Contains(detectedLoader, StringComparison.OrdinalIgnoreCase);
            return true;
        });
        // 找不到精确匹配就放宽：只按游戏版本匹配
        if (matched is null)
            matched = files.FirstOrDefault(f =>
                f.GameVersion.Split(',').Any(v => v.Trim().Equals(version, StringComparison.OrdinalIgnoreCase)));
        var file = matched ?? files[0];

        if (string.IsNullOrWhiteSpace(file.DownloadUrl))
        {
            ThemedMsg.Show("该版本缺少下载地址。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // 5) 下载到对应版本的 mods 目录
        var gameRoot = string.IsNullOrWhiteSpace(_config.GamePath) ? "." : _config.GamePath;
        var modsDir = Path.Combine(gameRoot, "versions", version, "mods");
        try
        {
            SetStatus($"正在下载 {file.FileName}…");
            SetBusy(true);
            Directory.CreateDirectory(modsDir);
            var dest = Path.Combine(modsDir, file.FileName);
            if (File.Exists(dest))
            {
                var ow = ThemedMsg.Show($"文件已存在：\n{file.FileName}\n\n覆盖？", "确认",
                    MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (ow != MessageBoxResult.Yes) return;
            }
            await DownloadFileAsync(file.DownloadUrl, dest, (dn, total) =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    var pct = total > 0 ? (int)(dn * 100 / total) : 0;
                    SetStatus($"下载中 {pct}%");
                }));
            });
            SetStatus($"已下载到：{dest}");
            ThemedMsg.Show($"模组已下载到版本 {version} 的 mods 目录。", "完成",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ThemedMsg.Show($"下载失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    /// <summary>简易版本选择弹窗：返回选中版本，取消返回 null。整体（含标题栏）跟随主题色。</summary>
    private string? PromptSelectVersion(List<string> versions)
    {
        var themeBg = (System.Windows.Media.Brush)FindResource("CardBgColor");
        var themeInk = (System.Windows.Media.Brush)FindResource("TextPrimary");
        var themeAccent = (System.Windows.Media.Brush)FindResource("ThemeColor");
        var themeBorder = (System.Windows.Media.Brush)FindResource("BorderColor");

        var dlg = new Window
        {
            Title = "选择目标游戏版本",
            Width = 380,
            Height = 240,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ResizeMode = ResizeMode.NoResize,
            // 去掉系统标题栏，自己画标题栏 → 整体跟随主题色
            WindowStyle = WindowStyle.None,
            AllowsTransparency = false,
            Background = themeBg,
            Foreground = themeInk,
            BorderBrush = themeBorder,
            BorderThickness = new Thickness(1)
        };

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) }); // 自定义标题栏
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 内容

        // 自定义标题栏：主题色背景 + 标题文字 + 关闭按钮
        var titleBar = new Border { Background = themeAccent, Height = 36 };
        var titlePanel = new DockPanel { Margin = new Thickness(12, 0, 8, 0) };
        var closeBtn = new Button
        {
            Content = "✕",
            Width = 28,
            Height = 24,
            Background = System.Windows.Media.Brushes.Transparent,
            Foreground = System.Windows.Media.Brushes.White,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(closeBtn, Dock.Right);
        var titleText = new TextBlock
        {
            Text = "选择目标游戏版本",
            Foreground = System.Windows.Media.Brushes.White,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 0)
        };
        titlePanel.Children.Add(closeBtn);
        titlePanel.Children.Add(titleText);
        titleBar.Child = titlePanel;
        Grid.SetRow(titleBar, 0);
        root.Children.Add(titleBar);

        // 拖动标题栏移动窗口
        titleBar.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) dlg.DragMove(); };
        closeBtn.Click += (_, _) => { dlg.DialogResult = false; };

        // 内容区
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock
        {
            Text = "选择要把模组装到哪个游戏版本：",
            FontSize = 14,
            Foreground = themeInk
        });
        var combo = new ComboBox { Margin = new Thickness(0, 12, 0, 0), Height = 32 };
        foreach (var v in versions) combo.Items.Add(v);
        combo.SelectedIndex = 0;
        panel.Children.Add(combo);
        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        var okBtn = new Button { Content = "确定", Width = 80, Height = 30, Margin = new Thickness(0, 0, 8, 0), Cursor = Cursors.Hand, Background = themeAccent, Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0) };
        var cancelBtn = new Button { Content = "取消", Width = 80, Height = 30, Cursor = Cursors.Hand, BorderThickness = new Thickness(1), Background = themeBg, Foreground = themeInk, BorderBrush = themeBorder };
        btnRow.Children.Add(okBtn);
        btnRow.Children.Add(cancelBtn);
        panel.Children.Add(btnRow);
        Grid.SetRow(panel, 1);
        root.Children.Add(panel);

        dlg.Content = root;

        string? result = null;
        okBtn.Click += (_, _) => { result = combo.SelectedItem?.ToString(); dlg.DialogResult = true; };
        cancelBtn.Click += (_, _) => { dlg.DialogResult = false; };
        return dlg.ShowDialog() == true ? result : null;
    }

    /// <summary>按资源类型计算默认保存目录（mod 会考虑版本隔离与自定义 Mod 目录）。</summary>
    private string ResolveModDownloadDir(string type)
    {
        var gamePath = string.IsNullOrWhiteSpace(_config.GamePath) ? ConfigService.DefaultGamePath() : _config.GamePath;
        return type switch
        {
            "resourcepack" => Path.Combine(gamePath, "resourcepacks"),
            "shader" => Path.Combine(gamePath, "shaderpacks"),
            "modpack" => Path.Combine(gamePath, "modpacks"),
            "datapack" => Path.Combine(gamePath, "datapacks"),
            _ => ResolveDefaultModsDir()
        };
    }

    private string ResolveDefaultModsDir()
    {
        var target = SelectedTargetVersion;
        if (!string.IsNullOrEmpty(target) && !target.StartsWith("（")
            && IsVersionIsolated(target))
            return Path.Combine(_config.GamePath, "versions", target, "mods");
        if (!string.IsNullOrWhiteSpace(_config.ModsPath))
            return _config.ModsPath;
        return Path.Combine(_config.GamePath, "mods");
    }

    private void BtnBrowseModDownloadDir_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择下载保存目录",
            InitialDirectory = Directory.Exists(TxtModDownloadDir.Text) ? TxtModDownloadDir.Text : ""
        };
        if (dlg.ShowDialog(this) == true)
            TxtModDownloadDir.Text = dlg.FolderName;
    }

    private void BtnOpenModDownloadDir_Click(object sender, RoutedEventArgs e)
    {
        var dir = TxtModDownloadDir.Text.Trim();
        if (string.IsNullOrWhiteSpace(dir))
        {
            ThemedMsg.Show("请先填写保存目录", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        OpenFolder(dir, createIfMissing: true);
    }

    // ===================== 全局设置 =====================

    private void GlobalSettingsTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        var tag = btn.Tag?.ToString() ?? "launch";
        _currentSettingsTab = tag;
        // 原来只改 Opacity 不改 Visibility，导致点击后看不到对应内容——此处真正切换页面
        GSetTab_Launch.Visibility = tag == "launch" ? Visibility.Visible : Visibility.Collapsed;
        GSetTab_Theme.Visibility = tag == "theme" ? Visibility.Visible : Visibility.Collapsed;
        GSetTab_Download.Visibility = tag == "download" ? Visibility.Visible : Visibility.Collapsed;
        GSetTab_Update.Visibility = tag == "update" ? Visibility.Visible : Visibility.Collapsed;
        HighlightFilterText(btn, new[] { GTabLaunch, GTabTheme, GTabDownload, GTabUpdate });
        SlideVerticalPill(GTabPill, GTabPillTransform, btn, GTabHost);
        FadeInContent(tag switch
        {
            "theme" => GSetTab_Theme,
            "download" => GSetTab_Download,
            "update" => GSetTab_Update,
            _ => (FrameworkElement)GSetTab_Launch
        }, 6);
    }

    // ===================== 版本更新 =====================

    private UpdateInfo? _latestUpdate;

    private async void BtnCheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        BtnCheckUpdate.IsEnabled = false;
        BtnInstallUpdate.IsEnabled = false;
        PbUpdate.Visibility = Visibility.Collapsed;
        TxtLatestVersion.Text = "检查中…";
        TxtUpdateNotes.Text = "";
        TxtUpdateStatus.Text = "正在读取官网版本信息…";

        try
        {
            var (info, error) = await UpdateService.CheckAsync(_config.UpdateSource);
            if (info == null)
            {
                TxtLatestVersion.Text = "—";
                TxtUpdateStatus.Text = $"检查更新失败：{error}";
                return;
            }

            _latestUpdate = info;
            TxtLatestVersion.Text = "v" + info.Version;
            TxtUpdateNotes.Text = string.IsNullOrWhiteSpace(info.Notes) ? "" : "· " + info.Notes;
            var sourceLine = string.IsNullOrWhiteSpace(_config.UpdateSource)
                ? $"\n更新源：{info.SourcePath}" : "";

            if (UpdateService.IsNewer(info.Version, AppInfo.Version))
            {
                BtnInstallUpdate.IsEnabled = true;
                TxtUpdateStatus.Text = $"发现新版本 v{info.Version}（当前 {AppInfo.DisplayVersion}），点击「下载并安装」获取安装包。{sourceLine}";
                SetStatus($"发现新版本 v{info.Version}");
            }
            else
            {
                TxtUpdateStatus.Text = $"当前已是最新版本（{AppInfo.DisplayVersion}）。{sourceLine}";
                SetStatus("已是最新版本");
            }
        }
        catch (Exception ex)
        {
            TxtLatestVersion.Text = "—";
            TxtUpdateStatus.Text = $"检查更新失败：{ex.Message}";
        }
        finally
        {
            BtnCheckUpdate.IsEnabled = true;
        }
    }

    private async void BtnInstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_latestUpdate == null) return;

        BtnCheckUpdate.IsEnabled = false;
        BtnInstallUpdate.IsEnabled = false;
        PbUpdate.Visibility = Visibility.Visible;
        PbUpdate.Value = 0;
        TxtUpdateStatus.Text = "正在下载安装包…";

        try
        {
            var progress = new Progress<double>(p =>
            {
                PbUpdate.Value = p;
                TxtUpdateStatus.Text = $"正在下载安装包… {p:F0}%";
            });
            var installer = await UpdateService.DownloadInstallerAsync(_latestUpdate, progress);

            TxtUpdateStatus.Text = $"安装包已下载：{installer}";
            SetStatus("安装包下载完成，正在启动安装程序");
            Process.Start(new ProcessStartInfo(installer) { UseShellExecute = true });

            ThemedMsg.Show("安装程序已启动，请按向导完成安装。\n安装完成后重新打开启动器即可，游戏与配置不会丢失。",
                "检查更新", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            TxtUpdateStatus.Text = $"下载失败：{ex.Message}";
            ThemedMsg.Show($"下载安装包失败：{ex.Message}", "更新失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            PbUpdate.Visibility = Visibility.Collapsed;
            BtnCheckUpdate.IsEnabled = true;
            BtnInstallUpdate.IsEnabled = true;
        }
    }

    private void BtnSaveUpdateSource_Click(object sender, RoutedEventArgs e)
    {
        var source = TxtUpdateSource.Text.Trim();

        // 远程更新源只允许 https：明文 http 会让中间人完整接管更新链路
        if (!UpdateService.IsAllowedSource(source))
        {
            ThemedMsg.Show("出于安全考虑，更新源只支持以 https:// 开头的地址（或本地 version.json 文件路径），不接受 http:// 明文地址。",
                "更新源无效", MessageBoxButton.OK, MessageBoxImage.Warning);
            TxtUpdateSource.Text = _config.UpdateSource;
            return;
        }

        _config.UpdateSource = source;
        SaveConfigOnly();
        TxtUpdateStatus.Text = string.IsNullOrWhiteSpace(_config.UpdateSource)
            ? "已清空更新源，检查更新时将读取程序目录下的 version.json。"
            : $"更新源已保存：{_config.UpdateSource}";
        SetStatus("更新源已保存");
    }

    private void BtnOpenUpdateSite_Click(object sender, RoutedEventArgs e)
    {
        var source = _latestUpdate?.SourcePath;
        string? target = null;

        if (!string.IsNullOrWhiteSpace(source))
        {
            if (source.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                target = source;
            }
            else
            {
                var dir = Path.GetDirectoryName(source);
                var index = dir == null ? null : Path.Combine(dir, "index.html");
                target = index != null && File.Exists(index) ? index : dir;
            }
        }

        if (string.IsNullOrWhiteSpace(target))
        {
            TxtUpdateStatus.Text = "请先点击「检查更新」定位官网，或在更新源中填写地址。";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            TxtUpdateStatus.Text = $"打开官网失败：{ex.Message}";
        }
    }

    /// <summary>设置侧边栏选中高亮：清除旧高亮后给当前按钮套主题色。</summary>
    private static void HighlightTab(Button selected, IEnumerable<Button> group)
    {
        foreach (var b in group)
        {
            b.ClearValue(Control.BackgroundProperty);
            b.ClearValue(Control.ForegroundProperty);
        }
        if (Application.Current.Resources["HoverColor"] is Brush hover)
            selected.Background = hover;
        if (Application.Current.Resources["AccentText"] is Brush theme)
            selected.Foreground = theme;
    }

    /// <summary>筛选胶囊组：只改变文字颜色（背景由滑动胶囊负责）。</summary>
    private static void HighlightFilterText(Button selected, IEnumerable<Button> group)
    {
        foreach (var b in group)
            b.ClearValue(Control.ForegroundProperty);
        if (Application.Current.Resources["AccentText"] is Brush theme)
            selected.Foreground = theme;
    }

    private void ThemeMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        var mode = ThemeService.NormalizeMode(btn.Tag?.ToString());

        // 渐变动画：先淡出 → 切换主题 → 再淡入
        PlayThemeTransition(() =>
        {
            ThemeService.SaveAndApplyMode(_config, mode);
            ConfigService.SaveGlobal(_config);
            UpdateThemeModeSelection(mode);
            UpdateThemeModeHint();
        });

        SetStatus(mode switch
        {
            ThemeService.ModeLight => "已切换为浅色模式",
            ThemeService.ModeDark => "已切换为深色模式（黑色主题 + 灰色界面）",
            _ => "外观已设为跟随系统"
        });
    }

    /// <summary>主题切换渐变动画：主内容区先淡出（200ms），切换主题，再淡入（300ms）。</summary>
    private void PlayThemeTransition(Action applyTheme)
    {
        if (MainContentArea is null || !_animationsEnabled)
        {
            applyTheme();
            return;
        }
        // 淡出
        var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(200));
        fadeOut.Completed += (_, _) =>
        {
            applyTheme();
            // 淡入
            var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(300));
            MainContentArea.BeginAnimation(OpacityProperty, fadeIn);
        };
        MainContentArea.BeginAnimation(OpacityProperty, fadeOut);
    }

    private void OnThemeApplied()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(OnThemeApplied));
            return;
        }
        UpdateThemeModeSelection(_config.ThemeMode);
        UpdateThemeModeHint();
        // 换肤后背景压暗层颜色要随主题调整
        ApplyPageBackground();
        if (Page_Launch != null && Page_Launch.Visibility == Visibility.Visible) RefreshDashboard();
    }

    /// <summary>高亮当前外观模式按钮：选中项使用主题色背景，未选中项透明描边。</summary>
    private void UpdateThemeModeSelection(string mode)
    {
        if (BtnThemeSystem is null) return;
        mode = ThemeService.NormalizeMode(mode);
        foreach (var (btn, m) in new[]
                 {
                     (BtnThemeSystem, ThemeService.ModeSystem),
                     (BtnThemeLight, ThemeService.ModeLight),
                     (BtnThemeDark, ThemeService.ModeDark)
                 })
        {
            if (m == mode)
            {
                btn.SetResourceReference(Control.BackgroundProperty, "ThemeColor");
                btn.Foreground = Brushes.White;
                btn.SetResourceReference(Control.BorderBrushProperty, "AccentText");
            }
            else
            {
                btn.Background = Brushes.Transparent;
                btn.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
                btn.SetResourceReference(Control.BorderBrushProperty, "ControlBorderColor");
            }
        }
        UpdateThemeModeHint();
    }

    private void UpdateThemeModeHint()
    {
        if (TxtThemeModeHint is null) return;
        var mode = ThemeService.NormalizeMode(_config.ThemeMode);
        var systemName = ThemeService.IsSystemDark() ? "深色" : "浅色";
        var activeName = ThemeService.IsDark ? "深色" : "浅色";
        TxtThemeModeHint.Text = mode switch
        {
            ThemeService.ModeLight => "当前：浅色模式（使用所选主题色）",
            ThemeService.ModeDark => "当前：深色模式（黑色主题色 + 灰色界面）",
            _ => $"当前：跟随系统（系统为{systemName}，界面为{activeName}）"
        };
    }

    private void ThemeColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        var hex = btn.Tag?.ToString();
        if (!string.IsNullOrWhiteSpace(hex))
        {
            ApplyTheme(hex);
            SetStatus(ThemeService.IsDark ? $"主题色已保存为 {btn.Content}（深色模式下主题色固定为黑色）" : $"主题色已切换为 {btn.Content}");
        }
    }

    private void ApplyTheme(string colorHex)
    {
        ThemeService.SaveAndApply(_config, colorHex);
        ConfigService.SaveGlobal(_config);
        UpdateThemeModeHint();

        // 换肤瞬间的色块光晕反馈
        if (!_animationsEnabled) return;
        if (ColorConverter.ConvertFromString(colorHex) is not Color color) return;
        if (ChkEnableAnimations.Parent is FrameworkElement host)
            UiAnimations.GlowExpand(host, color, 640);
    }

    private void ChkEnableAnimations_Click(object sender, RoutedEventArgs e)
    {
        _config.EnableAnimations = ChkEnableAnimations.IsChecked == true;
        _animationsEnabled = _config.EnableAnimations;
        Controls.PickaxeLoader.AnimationsEnabled = _animationsEnabled;
        UiAnimations.Enabled = _animationsEnabled;
        ConfigService.SaveGlobal(_config);
        SetStatus(_animationsEnabled ? "界面动画已开启" : "界面动画已关闭");
    }

    private void ChkUseSideBar_Click(object sender, RoutedEventArgs e)
    {
        _config.UseSideBar = ChkUseSideBar.IsChecked == true;
        ConfigService.SaveGlobal(_config);
        ApplyNavigationLayout();
        SetStatus(_config.UseSideBar ? "已切换为左侧边栏布局" : "已切换为顶部栏布局");
    }

    /// <summary>按配置切换导航形态：左侧边栏（默认）或顶部栏（旧样式）。</summary>
    private void ApplyNavigationLayout()
    {
        var side = _config.UseSideBar;
        SideNavBar.Visibility = side ? Visibility.Visible : Visibility.Collapsed;
        SideBarColumn.Width = new GridLength(side ? 76 : 0, GridUnitType.Pixel);

        // 头像与昵称统一由主页账户卡展示，布局切换不再需要额外处理

        Dispatcher.BeginInvoke(new Action(() => ResyncNavPill()),
            System.Windows.Threading.DispatcherPriority.Loaded);
    }

    // ===================== 个性化：侧边栏颜色与页面背景 =====================

    /// <summary>内置背景图 id（对应 Assets/backgrounds/&lt;id&gt;.png；缺文件时缩略图自动跳过）。</summary>
    private static readonly string[] BuiltinBackgroundIds = { "bg1", "bg2", "bg3", "bg4" };

    private static bool IsValidHexColor(string? hex)
    {
        if (string.IsNullOrEmpty(hex) || hex.Length != 7 || hex[0] != '#') return false;
        for (var i = 1; i < 7; i++)
        {
            var c = hex[i];
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F'))) return false;
        }
        return true;
    }

    private void SideBarColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string hex) return;
        ApplySideBarColor(hex);
    }

    private void BtnCustomSideBarColor_Click(object sender, RoutedEventArgs e)
    {
        var input = InputDialog.Show(this, "自定义侧边栏颜色", "输入颜色值（#RRGGBB），留空恢复跟随默认：", _config.SideBarColor);
        if (input is null) return;
        var hex = input.Trim();
        if (hex.Length == 0)
        {
            ApplySideBarColor("");
            return;
        }
        if (!IsValidHexColor(hex))
        {
            SetStatus("颜色格式无效，请输入 #RRGGBB（如 #1772E2）");
            return;
        }
        ApplySideBarColor(hex);
    }

    private void ApplySideBarColor(string hex)
    {
        ThemeService.SaveAndApplySideBarColor(_config, hex);
        ConfigService.SaveGlobal(_config);
        UpdateSideBarColorSelection();
        SetStatus(string.IsNullOrEmpty(hex)
            ? "侧边栏颜色已恢复默认（浅色白 / 深色深灰）"
            : $"侧边栏颜色已设为 {hex.ToUpperInvariant()}");
    }

    /// <summary>给当前选中的侧边栏色块加主题色描边。</summary>
    private void UpdateSideBarColorSelection()
    {
        if (SideBarColorHost is null) return;
        var current = _config.SideBarColor ?? "";
        foreach (var child in SideBarColorHost.Children)
        {
            if (child is not Button btn || btn.Tag is not string tag) continue;
            var selected = string.Equals(tag, current, StringComparison.OrdinalIgnoreCase);
            btn.BorderThickness = new Thickness(selected ? 2 : 1);
            btn.SetResourceReference(Control.BorderBrushProperty, selected ? "ThemeColor" : "ControlBorderColor");
        }
    }

    /// <summary>重建「页面背景」缩略图列表：无背景 → 内置图（加载失败跳过）→ 当前自定义图 → 添加入口。</summary>
    private void BuildBackgroundThumbs()
    {
        if (BgThumbHost is null) return;
        BgThumbHost.Children.Clear();

        BgThumbHost.Children.Add(MakeBackgroundThumb("", "无背景", null, false));

        foreach (var id in BuiltinBackgroundIds)
        {
            var bmp = LoadBitmapSafe($"/Assets/backgrounds/{id}.png", false);
            if (bmp is null) continue;
            BgThumbHost.Children.Add(MakeBackgroundThumb($"builtin:{id}", $"内置 · {id}", bmp, false));
        }

        var custom = _config.PageBackground ?? "";
        if (!string.IsNullOrEmpty(custom) && !custom.StartsWith("builtin:", StringComparison.Ordinal))
        {
            var bmp = File.Exists(custom) ? LoadBitmapSafe(custom, true) : null;
            if (bmp != null)
                BgThumbHost.Children.Add(MakeBackgroundThumb(custom, "自定义", bmp, true));
        }

        var addThumb = new Border
        {
            Width = 96,
            Height = 60,
            Margin = new Thickness(0, 0, 10, 10),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Child = new TextBlock
            {
                Text = "＋ 自定义图片…",
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center
            }
        };
        addThumb.SetResourceReference(Border.BackgroundProperty, "SubtleBgColor");
        addThumb.SetResourceReference(Border.BorderBrushProperty, "ControlBorderColor");
        if (addThumb.Child is TextBlock addLabel)
            addLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        addThumb.MouseLeftButtonUp += BtnPickCustomBg_Click;
        BgThumbHost.Children.Add(addThumb);

        UpdateBackgroundSelection();
    }

    /// <summary>生成一格 96×60 圆角缩略图；deletable 的格子带「×」角标并支持右键删除。</summary>
    private Border MakeBackgroundThumb(string value, string label, BitmapImage? preview, bool deletable)
    {
        var grid = new Grid();
        if (preview is not null)
        {
            grid.Children.Add(new Image { Source = preview, Stretch = Stretch.UniformToFill });
        }
        else
        {
            var placeholder = new TextBlock
            {
                Text = label,
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            placeholder.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            grid.Children.Add(placeholder);
        }
        if (deletable)
        {
            var close = new TextBlock
            {
                Text = "×",
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                Background = new SolidColorBrush(Color.FromArgb(0xB3, 0x22, 0x22, 0x22)),
                Width = 18,
                Height = 18,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 2, 0),
                Cursor = Cursors.Hand,
                Tag = value
            };
            close.MouseLeftButtonUp += BgThumb_Delete;
            grid.Children.Add(close);
        }

        var thumb = new Border
        {
            Width = 96,
            Height = 60,
            Margin = new Thickness(0, 0, 10, 10),
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Tag = value,
            Child = grid
        };
        thumb.SetResourceReference(Border.BackgroundProperty, "SubtleBgColor");
        thumb.MouseLeftButtonUp += BgThumb_Click;
        if (deletable) thumb.MouseRightButtonUp += BgThumb_Delete;
        return thumb;
    }

    /// <summary>高亮当前选中的背景缩略图（主题色描边）。</summary>
    private void UpdateBackgroundSelection()
    {
        if (BgThumbHost is null) return;
        var current = _config.PageBackground ?? "";
        foreach (var child in BgThumbHost.Children)
        {
            if (child is not Border b || b.Tag is not string value) continue;
            var selected = string.Equals(value, current, StringComparison.Ordinal);
            b.BorderThickness = new Thickness(selected ? 2 : 1);
            b.SetResourceReference(Border.BorderBrushProperty, selected ? "ThemeColor" : "ControlBorderColor");
        }
    }

    private void BgThumb_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border thumb || thumb.Tag is not string value) return;
        if (string.Equals(_config.PageBackground ?? "", value, StringComparison.Ordinal)) return;
        _config.PageBackground = value;
        ConfigService.SaveGlobal(_config);
        ApplyPageBackground();
        UpdateBackgroundSelection();
        SetStatus(string.IsNullOrEmpty(value) ? "已恢复无背景" : "页面背景已更新");
    }

    private void BtnPickCustomBg_Click(object sender, MouseButtonEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择背景图片",
            Filter = "图片文件 (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg|所有文件|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;

        string target;
        try
        {
            var dir = Path.Combine(ConfigService.UserDataDir, "backgrounds");
            Directory.CreateDirectory(dir);
            target = Path.Combine(dir, Guid.NewGuid().ToString("N") + Path.GetExtension(dlg.FileName).ToLowerInvariant());
            File.Copy(dlg.FileName, target, true);
        }
        catch (Exception ex)
        {
            SetStatus($"复制背景图失败：{ex.Message}");
            return;
        }

        _config.PageBackground = target;
        ConfigService.SaveGlobal(_config);
        ApplyPageBackground();
        BuildBackgroundThumbs();
        SetStatus("页面背景图已添加");
    }

    /// <summary>删除自定义背景图（「×」角标或右键触发；内置与「无背景」不可删）。</summary>
    private void BgThumb_Delete(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement el || el.Tag is not string path) return;
        if (string.IsNullOrEmpty(path) || path.StartsWith("builtin:", StringComparison.Ordinal)) return;
        try { if (File.Exists(path)) File.Delete(path); } catch { /* 文件被占用时仅移除引用 */ }
        if (string.Equals(_config.PageBackground, path, StringComparison.Ordinal))
        {
            _config.PageBackground = "";
            ApplyPageBackground();
        }
        ConfigService.SaveGlobal(_config);
        BuildBackgroundThumbs();
        SetStatus("已删除自定义背景图");
    }

    /// <summary>背景层需要压底的主页面（版本设置 / 模组详情覆盖页保持自身底色）。</summary>
    private FrameworkElement[]? _bgPages;
    private FrameworkElement[] BgPages => _bgPages ??= new FrameworkElement[]
        { Page_Launch, Page_Download, Page_Multiplayer, Page_Friends, Page_Accounts, Page_Settings, Page_More };

    /// <summary>按配置应用页面背景：有图时主页面底色透明并显示图片层；无图或加载失败时恢复默认底色。</summary>
    private void ApplyPageBackground()
    {
        if (BgLayerHost is null) return;
        var value = _config.PageBackground ?? "";
        BitmapImage? image = null;
        if (!string.IsNullOrEmpty(value))
        {
            image = value.StartsWith("builtin:", StringComparison.Ordinal)
                ? LoadBitmapSafe($"/Assets/backgrounds/{value["builtin:".Length..]}.png", false)
                : (File.Exists(value) ? LoadBitmapSafe(value, true) : null);
            if (image is null)
            {
                _config.PageBackground = "";
                ConfigService.SaveGlobal(_config);
                SetStatus("页面背景图加载失败，已回退为无背景");
            }
        }

        if (image is null)
        {
            ImgPageBg.Source = null;
            BgLayerHost.Visibility = Visibility.Collapsed;
            foreach (var page in BgPages)
                page.SetResourceReference(Panel.BackgroundProperty, "LightBgColor");
            return;
        }

        ImgPageBg.Source = image;
        var scrim = new SolidColorBrush(ThemeService.IsDark ? Color.FromArgb(0x66, 0, 0, 0) : Color.FromArgb(0x33, 0, 0, 0));
        scrim.Freeze();
        BgScrim.Background = scrim;
        BgLayerHost.Visibility = Visibility.Visible;
        foreach (var page in BgPages)
            if (page is Panel panel) panel.Background = Brushes.Transparent;
    }

    private void ChkEnableDoh_Click(object sender, RoutedEventArgs e)
    {
        _config.EnableDoh = ChkEnableDoh.IsChecked == true;
        AppInfo.DohEnabled = _config.EnableDoh;
        ConfigService.SaveGlobal(_config);
        SetStatus(_config.EnableDoh ? "已开启 DoH 解析下载域名" : "已关闭 DoH，改用系统 DNS");
    }

    private void ChkUseOnlineAvatar_Click(object sender, RoutedEventArgs e)
    {
        _config.UseOnlineAvatar = ChkUseOnlineAvatar.IsChecked == true;
        ConfigService.SaveGlobal(_config);
        SetStatus(_config.UseOnlineAvatar ? "已开启在线头像" : "已关闭在线头像，使用内置占位图");

        // 立即刷新当前头像显示（账号自定义头像优先，重算逻辑与 ApplySessionToUI 一致）
        ApplySessionToUI();
    }

    private void BtnSaveGlobalSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(TxtGlobalGamePath.Text))
            {
                ThemedMsg.Show("请填写有效的 .minecraft 路径", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            SaveGlobalConfig();
            SetStatus("全局设置已保存");
            ThemedMsg.Show("全局设置已保存", "成功", MessageBoxButton.OK, MessageBoxImage.Information);
            _ = RefreshLocalVersionsAsync();
        }
        catch (Exception ex)
        {
            ThemedMsg.Show($"保存失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnBrowseGamePath_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择 .minecraft 游戏目录",
            InitialDirectory = Directory.Exists(TxtGlobalGamePath.Text) ? TxtGlobalGamePath.Text : ""
        };
        if (dlg.ShowDialog(this) == true)
            TxtGlobalGamePath.Text = dlg.FolderName;
    }

    private void BtnBrowseModsPath_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择 Mod 保存目录",
            InitialDirectory = Directory.Exists(TxtModsPath.Text) ? TxtModsPath.Text : ""
        };
        if (dlg.ShowDialog(this) == true)
            TxtModsPath.Text = dlg.FolderName;
    }

    private void BtnBrowseJava_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new System.Windows.Forms.OpenFileDialog
        {
            Filter = "Java 可执行文件|java.exe|所有文件|*.*",
            Title = "选择 Java 可执行文件"
        };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            TxtGlobalJavaPath.Text = dlg.FileName;
    }

    private async void BtnDownloadJava_Click(object sender, RoutedEventArgs e)
    {
        // 按钮 Tag 指定大版本（8 / 17 / 21），默认 21
        var major = 21;
        if (sender is FrameworkElement fe && fe.Tag is string tag && int.TryParse(tag, out var m))
            major = m;

        var hint = major switch
        {
            8 => "（适用于 1.16.5 及以下）",
            17 => "（适用于 1.18 ~ 1.20.4）",
            _ => "（适用于 1.20.5 及以上）"
        };
        var r = ThemedMsg.Show($"将自动下载并安装 Java {major} {hint} (Temurin) 到启动器目录，约 180MB。继续吗？",
            "下载 Java", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r != MessageBoxResult.Yes) return;
        try
        {
            SetStatus($"正在下载 Java {major}...");
            SetBusy(true);
            await JavaInstaller.InstallAsync(major, (downloaded, total) =>
            {
                Dispatcher.Invoke(() =>
                {
                    if (total > 0)
                    {
                        SetProgress(downloaded, total);
                        SetStatus($"正在下载 Java {major}：{downloaded / 1024 / 1024}MB / {total / 1024 / 1024}MB");
                    }
                    else
                    {
                        SetBusy(true);
                        SetStatus($"正在下载 Java {major}...");
                    }
                });
            });
            TxtGlobalJavaPath.Text = JavaInstaller.GetJavaPath(major);
            SetStatus($"Java {major} 安装完成");
            ThemedMsg.Show($"Java {major} 安装完成，已自动填入 Java 路径。", "成功", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ThemedMsg.Show($"Java 下载失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            SetStatus("Java 下载失败");
        }
        finally
        {
            SetBusy(false);
        }
    }

    /// <summary>JVM 参数预设：选中后填入参数框，用户可再手动微调。</summary>
    private void CmbJvmPreset_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TxtJvmArgs == null) return;
        var tag = (CmbJvmPreset.SelectedItem as ComboBoxItem)?.Tag as string ?? "none";
        TxtJvmArgs.Text = tag switch
        {
            "g1" => "-XX:+UseG1GC -XX:MaxGCPauseMillis=50 -XX:G1NewSizePercent=20 -XX:G1ReservePercent=20",
            "bigpack" => "-XX:+UseG1GC -XX:MaxGCPauseMillis=60 -XX:G1HeapRegionSize=8M -XX:+ParallelRefProcEnabled -XX:+AlwaysPreTouch",
            "zgc" => "-XX:+UseZGC -XX:+ZGenerational -XX:ZCollectionInterval=5",
            "low" => "-XX:+UseSerialGC -Xss1M -XX:MaxGCPauseMillis=100",
            _ => ""
        };
    }

    /// <summary>根据物理内存与该版本已装 Mod 数量给出内存建议值。</summary>
    private void BtnSuggestMemory_Click(object sender, RoutedEventArgs e)
    {
        var totalMb = GetTotalPhysicalMemoryMb();
        var modCount = 0;
        try
        {
            // _managingVersion 初值是 ""（永不为 null），必须用 IsNullOrEmpty 判断是否已打开版本设置
            var dir = !string.IsNullOrEmpty(_managingVersion)
                ? ResolveManagingModsDir()
                : (!string.IsNullOrWhiteSpace(_config.ModsPath) ? _config.ModsPath : Path.Combine(_config.GamePath, "mods"));
            if (Directory.Exists(dir))
                modCount = Directory.GetFiles(dir, "*.jar").Length;
        }
        catch { }

        // 基础 2GB，每 40 个 Mod 加 1GB，上限为物理内存的一半且不超过 16GB
        var suggest = 2048 + Math.Min(6, (modCount / 40)) * 1024;
        var cap = (int)Math.Max(2048, Math.Min(16384, totalMb / 2));
        suggest = Math.Min(suggest, cap);
        suggest = (int)(Math.Round(suggest / 512.0) * 512);

        SliderGlobalRam.Value = Math.Max(SliderGlobalRam.Minimum, Math.Min(SliderGlobalRam.Maximum, suggest));
        _config.GlobalRamMb = (int)SliderGlobalRam.Value;
        SaveConfigOnly();
        TxtGlobalMemoryInfo.Text = $"系统内存 {totalMb} MB，已装 {modCount} 个 Mod → 建议分配 {(int)SliderGlobalRam.Value} MB";
        SetStatus($"已应用内存建议：{(int)SliderGlobalRam.Value} MB");
    }

    private static long GetTotalPhysicalMemoryMb()
    {
        try { return GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1024 / 1024; }
        catch { return 8192; }
    }

    private void ChkQuitAfterLaunch_Click(object sender, RoutedEventArgs e)
    {
        _config.QuitAfterLaunch = ChkQuitAfterLaunch.IsChecked == true;
        SaveConfigOnly();
        SetStatus(_config.QuitAfterLaunch ? "将在游戏启动后自动退出启动器" : "游戏启动后保持启动器开启");
    }

    private void ChkOfflineMode_Click(object sender, RoutedEventArgs e)
    {
        _config.OfflineMode = ChkOfflineMode.IsChecked == true;
        SaveConfigOnly();
        SetStatus(_config.OfflineMode
            ? "已开启离线模式：将使用离线用户名启动，不连接微软服务器"
            : "已关闭离线模式：使用微软账号登录");
    }

    /// <summary>测速：分别请求官方与 BMCLAPI 的版本清单，取更快的一个。</summary>
    private async void BtnTestMirror_Click(object sender, RoutedEventArgs e)
    {
        TxtMirrorSpeed.Text = "正在测速…";
        var official = await MeasureAsync("https://piston-meta.mojang.com/mc/game/version_manifest_v2.json");
        var bmcl = await MeasureAsync("https://bmclapi2.bangbang93.com/mc/game/version_manifest_v2.json");

        string Show(long ms) => ms < 0 ? "超时" : ms + " ms";
        TxtMirrorSpeed.Text = $"官方：{Show(official)}　BMCLAPI：{Show(bmcl)}";

        var useBmcl = bmcl > 0 && (official < 0 || bmcl < official);
        CmbDownloadSource.SelectedIndex = useBmcl ? 1 : 0;
        _config.DownloadSource = useBmcl ? "bmclapi" : "official";
        SaveConfigOnly();
        _launchService.Configure(_config.GamePath, _config.DownloadSource, _config.MaxDownloadThreads);
        TxtMirrorSpeed.Text += useBmcl ? "　→ 已切换到 BMCLAPI 镜像" : "　→ 已选择官方源";
        SetStatus("下载源测速完成");
    }

    private static async Task<long> MeasureAsync(string url)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            using var req = new HttpRequestMessage(HttpMethod.Head, url);
            using var resp = await DownloadHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            sw.Stop();
            return resp.IsSuccessStatusCode ? sw.ElapsedMilliseconds : -1;
        }
        catch { return -1; }
    }

    /// <summary>生成诊断报告 zip 并打开所在目录。</summary>
    private void BtnBuildDiagnostic_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SetBusy(true);
            var zip = DiagnosticsService.Build(_config.GamePath, _managingVersion);
            SetBusy(false);
            ThemedMsg.Show($"诊断报告已生成：\n{zip}\n\n反馈问题时直接附上这个文件即可（不含账号令牌）。",
                "生成完成", MessageBoxButton.OK, MessageBoxImage.Information);
            OpenFolder(Path.GetDirectoryName(zip)!);
        }
        catch (Exception ex)
        {
            SetBusy(false);
            ThemedMsg.Show($"生成诊断报告失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnOpenGameLogs_Click(object sender, RoutedEventArgs e) =>
        OpenFolder(Path.Combine(_config.GamePath, "logs"), createIfMissing: true);

    /// <summary>打开实时日志查看器（优先版本隔离目录的 latest.log）。</summary>
    private void BtnOpenLogViewer_Click(object sender, RoutedEventArgs e)
    {
        var candidates = new[]
        {
            !string.IsNullOrEmpty(_managingVersion)
                ? Path.Combine(_config.GamePath, "versions", _managingVersion, "logs", "latest.log") : null,
            Path.Combine(_config.GamePath, "logs", "latest.log")
        };
        var path = candidates.Where(p => p != null).Select(p => p!)
            .FirstOrDefault(File.Exists) ?? candidates[1]!;

        var win = new Dialogs.LogViewerWindow(path) { Owner = this };
        win.Show();
    }

    private void BtnOpenSaves_Click(object sender, RoutedEventArgs e) =>
        OpenFolder(Path.Combine(_config.GamePath, "saves"), createIfMissing: true);

    private void BtnOpenScreenshots_Click(object sender, RoutedEventArgs e) =>
        OpenFolder(Path.Combine(_config.GamePath, "screenshots"), createIfMissing: true);

    /// <summary>把当前版本的 Mod 列表、内存、Java、JVM 参数导出为 Markdown 清单。</summary>
    private void BtnExportVersionConfig_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_managingVersion)) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出配置清单",
            Filter = "Markdown|*.md|文本文件|*.txt",
            FileName = $"SGCL-{_managingVersion}-配置清单.md"
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"# SGCL 配置清单 — {_managingVersion}");
            sb.AppendLine();
            sb.AppendLine($"- 导出时间：{DateTime.Now:yyyy-MM-dd HH:mm}");
            sb.AppendLine($"- 内存分配：{_config.GlobalRamMb} MB");
            sb.AppendLine($"- Java 路径：{(_config.JavaPath is { Length: > 0 } j ? j : "自动探测")}");
            sb.AppendLine($"- JVM 参数：{(_config.JvmArguments is { Length: > 0 } a ? a : "无")}");
            sb.AppendLine($"- 游玩记录：{PlaytimeService.GetSummary(_managingVersion)}");
            sb.AppendLine();
            sb.AppendLine("## Mod 列表");
            sb.AppendLine();

            var modsDir = ResolveManagingModsDir();
            if (Directory.Exists(modsDir))
            {
                foreach (var f in Directory.GetFiles(modsDir).OrderBy(Path.GetFileName))
                {
                    if (!f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) &&
                        !f.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase)) continue;
                    var disabled = f.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
                    sb.AppendLine($"- [{(disabled ? " " : "x")}] {Path.GetFileName(f)}");
                }
            }
            File.WriteAllText(dlg.FileName, sb.ToString(), System.Text.Encoding.UTF8);
            SetStatus("配置清单已导出");
            ThemedMsg.Show("配置清单已导出。", "完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ThemedMsg.Show($"导出失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SliderThreads_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtThreadsValue != null)
            TxtThreadsValue.Text = ((int)SliderThreads.Value).ToString();
    }

    private void SliderGlobalRam_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtGlobalRamValue != null)
            TxtGlobalRamValue.Text = $"{(int)SliderGlobalRam.Value} MB";
    }

    private void SliderVSettingsRam_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtVSettingsRamValue != null)
            TxtVSettingsRamValue.Text = $"{(int)SliderVSettingsRam.Value} MB";
    }

    // ===================== 版本设置 =====================

    private void VersionTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        var tag = btn.Tag?.ToString() ?? "overview";
        _currentVersionTab = tag;
        SelectVersionTab(tag);
        HighlightFilterText(btn, new[]
        {
            VTabOverview, VTabSettings, VTabMods, VTabResourcepack, VTabShader, VTabWorld, VTabServer
        });
        SlideVerticalPill(VTabPill, VTabPillTransform, btn, VTabHost);
    }

    /// <summary>版本设置页各 Tab 的真实切换（原来只改 Opacity，内容永远不切换）。</summary>
    private void SelectVersionTab(string tag)
    {
        var subTags = VersionSubTabs;
        var isSub = Array.IndexOf(subTags, tag) >= 0;

        VSetTab_Overview.Visibility = tag == "overview" ? Visibility.Visible : Visibility.Collapsed;
        VSetTab_Settings.Visibility = tag == "settings" ? Visibility.Visible : Visibility.Collapsed;
        VSetTab_Mods.Visibility = tag == "mods" ? Visibility.Visible : Visibility.Collapsed;
        VSetTab_Sub.Visibility = isSub ? Visibility.Visible : Visibility.Collapsed;

        TxtSettingsTitle.Text = tag switch
        {
            "settings" => "版本设置",
            "mods" => "模组管理",
            "resourcepack" => "资源包",
            "shader" => "光影包",
            "world" => "世界",
            "server" => "服务器",
            _ => "版本概览"
        };
        if (tag == "mods") LoadVersionMods();
        if (isSub)
        {
            TxtSubTitle.Text = TxtSettingsTitle.Text;
            LoadSubItems(tag);
        }
        FadeInContent(tag switch
        {
            "overview" => VSetTab_Overview,
            "settings" => VSetTab_Settings,
            "mods" => VSetTab_Mods,
            _ => (FrameworkElement)VSetTab_Sub
        }, 6);
    }

    // ===================== 版本设置：资源包/光影/世界/服务器 =====================

    private string _subTabKind = "resourcepack";

    /// <summary>子页对应的目录（版本隔离时放在版本目录内，否则放在全局游戏目录）。</summary>
    private string ResolveSubDir(string kind)
    {
        var isolated = !string.IsNullOrEmpty(_managingVersion) && IsVersionIsolated(_managingVersion);
        var root = isolated
            ? Path.Combine(_config.GamePath, "versions", _managingVersion)
            : _config.GamePath;
        return kind switch
        {
            "resourcepack" => Path.Combine(root, "resourcepacks"),
            "shader" => Path.Combine(root, "shaderpacks"),
            "world" => Path.Combine(root, "saves"),
            _ => root
        };
    }

    private void LoadSubItems(string kind)
    {
        _subTabKind = kind;
        LstSubItems.Items.Clear();

        var dir = ResolveSubDir(kind);
        if (kind == "server")
        {
            var file = Path.Combine(dir, "servers.dat");
            if (File.Exists(file))
                LstSubItems.Items.Add(new NamedPathItem { Name = "servers.dat", Path = file });
            else
                LstSubItems.Items.Add(new NamedPathItem
                {
                    Name = "还没有服务器列表",
                    Path = "进入游戏后在「多人游戏」添加服务器，会生成 servers.dat"
                });
            return;
        }

        if (!Directory.Exists(dir))
        {
            LstSubItems.Items.Add(new NamedPathItem { Name = "目录尚未创建", Path = "点击上方「打开文件夹」可自动创建" });
            return;
        }
        try
        {
            foreach (var d in Directory.GetDirectories(dir).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                LstSubItems.Items.Add(new NamedPathItem { Name = Path.GetFileName(d), Path = d });
            foreach (var f in Directory.GetFiles(dir).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                LstSubItems.Items.Add(new NamedPathItem { Name = Path.GetFileName(f), Path = f });
            if (LstSubItems.Items.Count == 0)
                LstSubItems.Items.Add(new NamedPathItem { Name = "这里还没有内容", Path = dir });
        }
        catch (Exception ex)
        {
            ThemedMsg.Show($"读取列表失败：{ex.Message}", "提示",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnOpenSubFolder_Click(object sender, RoutedEventArgs e) =>
        OpenFolder(ResolveSubDir(_subTabKind), createIfMissing: _subTabKind != "server");

    private void BtnRefreshSubItems_Click(object sender, RoutedEventArgs e) => LoadSubItems(_subTabKind);

    private void BtnSaveVersionSettings_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_managingVersion)) return;
        try
        {
            _versionConfig.IsVersionIsolated = CmbVersionIsolation.SelectedIndex == 0;
            _versionConfig.RamMb = (int)SliderVSettingsRam.Value;
            _versionConfig.JavaPath = TxtVJavaPath.Text;
            ConfigService.SaveVersion(_config.GamePath, _managingVersion, _versionConfig);
            SetStatus("版本设置已保存");
            ThemedMsg.Show($"版本「{_managingVersion}」的设置已保存", "成功",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ThemedMsg.Show($"保存失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>在版本概览描述后追加游玩统计与推荐 Java 版本。</summary>
    private void AppendPlaytimeToOverview(string version)
    {
        var extra = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(_versionConfig.Description))
            extra.AppendLine(_versionConfig.Description);

        var stat = PlaytimeService.GetSummary(version);
        if (!string.IsNullOrWhiteSpace(stat)) extra.AppendLine(stat);

        var recommend = JavaInstaller.RecommendMajor(version);
        extra.Append($"推荐 Java {recommend}");
        var installed = JavaInstaller.IsInstalledFor(recommend);
        extra.Append(installed ? "（已安装）" : "（未安装，可在设置中下载）");

        TxtVOverviewDesc.Text = extra.ToString().Trim();
    }

    private void BtnModifyDesc_Click(object sender, RoutedEventArgs e)
    {
        var input = InputDialog.Show(this, "修改版本描述", "请输入版本描述：", _versionConfig.Description);
        if (input != null)
        {
            _versionConfig.Description = input;
            TxtVOverviewDesc.Text = input;
            if (!string.IsNullOrEmpty(_managingVersion))
                ConfigService.SaveVersion(_config.GamePath, _managingVersion, _versionConfig);
        }
    }

    private void BtnRenameVersion_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_managingVersion)) return;
        var input = InputDialog.Show(this, "重命名版本", "请输入新的版本名称：", _managingVersion)?.Trim();
        if (string.IsNullOrWhiteSpace(input) || input == _managingVersion) return;
        if (input is "." or ".." || input.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            ThemedMsg.Show("版本名包含 Windows 不支持的字符，请更换名称。", "无效名称",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            var oldName = _managingVersion;
            var oldDir = Path.Combine(_config.GamePath, "versions", oldName);
            var newDir = Path.Combine(_config.GamePath, "versions", input);
            if (Directory.Exists(newDir))
            {
                ThemedMsg.Show("该版本名已存在", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            Directory.Move(oldDir, newDir);

            // 版本目录改名后，内部的 <名字>.json / <名字>.jar 也要同步改名，否则启动器识别不到
            var oldJson = Path.Combine(newDir, oldName + ".json");
            var newJson = Path.Combine(newDir, input + ".json");
            if (File.Exists(oldJson))
            {
                try
                {
                    var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(oldJson)) as System.Text.Json.Nodes.JsonObject;
                    if (node != null)
                    {
                        node["id"] = input;
                        File.WriteAllText(oldJson, node.ToJsonString());
                    }
                }
                catch { /* 版本 json 解析失败时仅改名，不影响使用 */ }
                File.Move(oldJson, newJson);
            }

            var oldJar = Path.Combine(newDir, oldName + ".jar");
            var newJar = Path.Combine(newDir, input + ".jar");
            if (File.Exists(oldJar)) File.Move(oldJar, newJar);

            _managingVersion = input;
            TxtVOverviewName.Text = input;
            _ = RefreshLocalVersionsAsync();
        }
        catch (Exception ex)
        {
            ThemedMsg.Show($"重命名失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnDeleteVersion_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_managingVersion)) return;

        if (_gameProcess != null && !_gameProcess.HasExited)
        {
            ThemedMsg.Show("游戏正在运行，请先关闭游戏再删除版本（否则文件被占用会删除失败）。",
                "无法删除", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var version = _managingVersion;
        var dir = Path.Combine(_config.GamePath, "versions", version);
        var r = ThemedMsg.Show(
            $"确定删除版本 {version}？\n\n将删除：\n{dir}\n\n此操作不可恢复！",
            "确认删除", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (r != MessageBoxResult.Yes) return;

        try
        {
            // 1) 删除版本目录（清掉只读属性，避免 Forge 安装文件删不掉）
            ForceDeleteDirectory(dir);

            // 2) 清掉 Forge/NeoForge 注入到 launcher_profiles.json 的启动配置
            RemoveLauncherProfiles(version);

            // 3) 清理启动器内的缓存与选中状态，避免残留显示
            _installedVersionsCache.Remove(version);
            if (CmbLocalVersions.Items.Contains(version))
                CmbLocalVersions.Items.Remove(version);
            if (CmbTargetVersion.Items.Contains(version))
                CmbTargetVersion.Items.Remove(version);

            _managingVersion = "";
            TxtVOverviewName.Text = "";
            ShowPage(Page_Launch);
            _ = RefreshLocalVersionsAsync();
            SetStatus($"已删除版本：{version}");
        }
        catch (Exception ex)
        {
            ThemedMsg.Show(
                $"删除失败：{ex.Message}\n\n路径：{dir}\n" +
                "请确认游戏已关闭、文件夹没有被资源管理器或杀毒软件占用后重试。",
                "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>递归清掉只读/隐藏属性后删除目录，确保不留残留文件。</summary>
    private static void ForceDeleteDirectory(string dir)
    {
        if (!Directory.Exists(dir)) return;

        foreach (var file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
        {
            try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
        }
        foreach (var sub in Directory.GetDirectories(dir, "*", SearchOption.AllDirectories))
        {
            try { File.SetAttributes(sub, FileAttributes.Directory); } catch { }
        }

        Directory.Delete(dir, true);
    }

    /// <summary>删除 launcher_profiles.json 中指向该版本的启动配置（Forge 安装器会写入）。</summary>
    private void RemoveLauncherProfiles(string version)
    {
        var path = Path.Combine(_config.GamePath, "launcher_profiles.json");
        if (!File.Exists(path)) return;

        try
        {
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject root) return;
            if (root["profiles"] is not JsonObject profiles) return;

            var removeKeys = new List<string>();
            foreach (var pair in profiles)
            {
                if (pair.Value is JsonObject profile
                    && string.Equals(profile["lastVersionId"]?.GetValue<string>(), version,
                        StringComparison.OrdinalIgnoreCase))
                    removeKeys.Add(pair.Key);
            }
            if (removeKeys.Count == 0) return;

            foreach (var key in removeKeys)
                profiles.Remove(key);

            File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // launcher_profiles.json 损坏/被占用时忽略，不影响版本本身已删除
        }
    }

    private void BtnOpenVersionFolder_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_managingVersion)) return;
        OpenFolder(Path.Combine(_config.GamePath, "versions", _managingVersion));
    }

    private string ResolveManagingModsDir()
    {
        if (_versionConfig.IsVersionIsolated || _config.IsolateAllVersions)
            return Path.Combine(_config.GamePath, "versions", _managingVersion, "mods");
        return !string.IsNullOrWhiteSpace(_config.ModsPath)
            ? _config.ModsPath
            : Path.Combine(_config.GamePath, "mods");
    }

    private void BtnOpenModsFolder_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_managingVersion)) return;
        var dir = ResolveManagingModsDir();
        OpenFolder(dir, createIfMissing: true);
    }

    /// <summary>检查目标路径所在磁盘剩余空间是否足够。</summary>
    private static bool HasEnoughDiskSpace(string path, long requiredBytes)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root)) return true;
            var drive = new DriveInfo(root);
            return !drive.IsReady || drive.AvailableFreeSpace >= requiredBytes;
        }
        catch { return true; }
    }

    /// <summary>游戏运行中刷新状态栏：已运行时长与进程内存。</summary>
    private void UpdateGameMonitor()
    {
        var p = _gameProcess;
        if (p == null) return;
        try
        {
            if (p.HasExited) return;
            p.Refresh();
            var elapsed = DateTime.Now - p.StartTime;
            var span = elapsed.TotalHours >= 1
                ? $"{(int)elapsed.TotalHours} 小时 {elapsed.Minutes} 分"
                : $"{elapsed.Minutes} 分 {elapsed.Seconds} 秒";
            var memMb = p.WorkingSet64 / 1024 / 1024;
            SetStatus($"游戏运行中 · {span} · 内存 {memMb} MB");
        }
        catch { /* 进程刚退出或无权限读取时忽略 */ }
    }

    /// <summary>打开文件夹，带容错提示（原来直接 Process.Start 出错会崩溃）。</summary>
    private void OpenFolder(string dir, bool createIfMissing = false)
    {
        try
        {
            if (createIfMissing) Directory.CreateDirectory(dir);
            if (!Directory.Exists(dir))
            {
                ThemedMsg.Show($"文件夹不存在：\n{dir}", "提示",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ThemedMsg.Show($"无法打开文件夹：{ex.Message}", "错误",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnRefreshVersionMods_Click(object sender, RoutedEventArgs e) => LoadVersionMods();

    private void LoadVersionMods()
    {
        LstVersionMods.Items.Clear();
        if (string.IsNullOrEmpty(_managingVersion)) return;
        var dir = ResolveManagingModsDir();
        if (!Directory.Exists(dir))
        {
            LstVersionMods.Items.Add(new ModFileInfo { Name = "尚未安装 Mod", Size = "点击上方「从文件安装」添加模组" });
            return;
        }
        try
        {
            var files = Directory.GetFiles(dir)
                .Where(f => f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
                         || f.EndsWith(".litemod", StringComparison.OrdinalIgnoreCase)
                         || f.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase))
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            // 先收集已启用模组提供的 id，用于判断“缺少前置”
            var metas = new Dictionary<string, ModMeta?>(StringComparer.OrdinalIgnoreCase);
            var providedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in files)
            {
                if (f.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                {
                    metas[f] = null;
                    continue;
                }
                var meta = ModAnalyzer.TryRead(f);
                metas[f] = meta;
                if (!string.IsNullOrWhiteSpace(meta?.Id)) providedIds.Add(meta!.Id!);
            }

            // 同名主干出现多次即视为重复
            var duplicateKeys = files
                .GroupBy(f => ModAnalyzer.NormalizeBaseName(Path.GetFileName(f)), StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var f in files)
            {
                var info = new FileInfo(f);
                var disabled = info.Name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
                var notes = new List<string>();

                if (disabled)
                {
                    notes.Add("已禁用");
                }
                else
                {
                    if (duplicateKeys.Contains(ModAnalyzer.NormalizeBaseName(info.Name)))
                        notes.Add("重复");

                    var meta = metas[f];
                    if (meta != null)
                    {
                        var missing = meta.Required
                            .Where(id => !providedIds.Contains(id))
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .ToList();
                        if (missing.Count > 0)
                            notes.Add("可能缺少前置：" + string.Join("、", missing.Take(3)));
                    }
                }

                LstVersionMods.Items.Add(new ModFileInfo
                {
                    Name = info.Name,
                    FullPath = f,
                    IsEnabled = !disabled,
                    Size = info.Length < 1024 * 1024
                        ? $"{info.Length / 1024.0:F1} KB"
                        : $"{info.Length / 1024.0 / 1024.0:F1} MB",
                    Note = string.Join(" · ", notes)
                });
            }

            if (LstVersionMods.Items.Count == 0)
                LstVersionMods.Items.Add(new ModFileInfo { Name = "尚未安装 Mod", Size = "点击上方「从文件安装」添加模组" });
        }
        catch (Exception ex)
        {
            ThemedMsg.Show($"读取 Mod 列表失败：{ex.Message}", "错误",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>切换启用/禁用：通过把文件名在 .jar 与 .jar.disabled 之间重命名实现，不移动文件。</summary>
    private void ToggleSelectedMod()
    {
        if (LstVersionMods.SelectedItem is not ModFileInfo mod || string.IsNullOrEmpty(mod.FullPath))
        {
            ThemedMsg.Show("请先在列表中选择一个 Mod。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            string target;
            if (mod.FullPath.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                target = mod.FullPath[..^".disabled".Length];
            else
                target = mod.FullPath + ".disabled";

            if (File.Exists(target))
            {
                ThemedMsg.Show("目标文件名已存在，请先处理重复的 Mod。", "无法切换",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            File.Move(mod.FullPath, target);
            var enabled = !target.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
            SetStatus($"{Path.GetFileName(target)} 已{(enabled ? "启用" : "禁用")}");
            LoadVersionMods();
        }
        catch (Exception ex)
        {
            ThemedMsg.Show($"切换失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnToggleVersionMod_Click(object sender, RoutedEventArgs e) => ToggleSelectedMod();

    private void LstVersionMods_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (LstVersionMods.SelectedItem is ModFileInfo) ToggleSelectedMod();
    }

    private async void BtnInstallModFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new System.Windows.Forms.OpenFileDialog
        {
            Filter = "模组文件|*.jar;*.litemod|所有文件|*.*",
            Title = "选择模组文件"
        };
        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        if (string.IsNullOrEmpty(_managingVersion)) return;
        try
        {
            var dir = ResolveManagingModsDir();
            Directory.CreateDirectory(dir);
            var dest = Path.Combine(dir, Path.GetFileName(dlg.FileName));
            if (File.Exists(dest) && ThemedMsg.Show("同名 Mod 已存在，是否覆盖？", "确认覆盖",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            File.Copy(dlg.FileName, dest, true);
            LoadVersionMods();
            SetStatus($"已安装：{Path.GetFileName(dlg.FileName)}");
        }
        catch (Exception ex)
        {
            ThemedMsg.Show($"安装失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ===================== 工具 =====================

    /// <summary>版本是否隔离：单版本开关开启，或全局「隔离所有版本」开启。</summary>
    private bool IsVersionIsolated(string version) =>
        _config.IsolateAllVersions
        || ConfigService.LoadVersion(_config.GamePath, version).IsVersionIsolated;

    /// <summary>合并用户 JVM 参数与垃圾回收器设置。</summary>
    private string BuildEffectiveJvmArgs()
    {
        var args = (_config.JvmArguments ?? "").Trim();
        switch (_config.GcMode)
        {
            case "g1":
                args = (args + " -XX:+UseG1GC -XX:MaxGCPauseMillis=50").Trim();
                break;
            case "zgc":
                args = (args + " -XX:+UseZGC").Trim();
                break;
        }
        return args;
    }

    private void SetStatus(string text)
    {
        TxtStatus.Text = text;
        if (TxtDownloadStatus != null)
            TxtDownloadStatus.Text = text;
    }

    /// <summary>驱动主页与下载页的不确定进度；进度条始终可见。</summary>
    private void SetBusy(bool indeterminate)
    {
        foreach (var pb in ProgressBars)
        {
            if (pb is null) continue;
            pb.Visibility = Visibility.Visible;
            pb.BeginAnimation(ProgressBar.ValueProperty, null);
            pb.IsIndeterminate = indeterminate;
            pb.Maximum = 100;
            pb.Value = 0;
        }
        SetProgressLabels(indeterminate ? "…" : "0%");
        SetLoaderVisibility(indeterminate);
    }

    /// <summary>显示真实百分比；确定进度执行期间也保留镐子动画。</summary>
    private void SetProgress(double value, double max)
    {
        var safeMax = max > 0 ? max : 100;
        var target = Math.Clamp(value, 0, safeMax);
        foreach (var pb in ProgressBars)
        {
            if (pb is null) continue;
            pb.Visibility = Visibility.Visible;
            pb.IsIndeterminate = false;
            var sameScale = Math.Abs(pb.Maximum - safeMax) < 0.001;
            var from = sameScale ? Math.Min(pb.Value, safeMax) : 0;
            pb.BeginAnimation(ProgressBar.ValueProperty, null);
            pb.Maximum = safeMax;
            pb.Value = from;
            if (_animationsEnabled)
            {
                pb.BeginAnimation(ProgressBar.ValueProperty,
                    new DoubleAnimation(from, target, TimeSpan.FromMilliseconds(140))
                    {
                        EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
                        FillBehavior = FillBehavior.HoldEnd
                    });
            }
            else
            {
                pb.BeginAnimation(ProgressBar.ValueProperty, null);
                pb.Value = target;
            }
        }
        SetProgressLabels($"{target / safeMax * 100:F0}%");
        SetLoaderVisibility(target < safeMax);
    }

    private void SetProgressLabels(string text)
    {
        if (TxtProgressPercent != null) TxtProgressPercent.Text = text;
        if (TxtDownloadProgressPercent != null) TxtDownloadProgressPercent.Text = text;
    }

    private void SetLoaderVisibility(bool active)
    {
        var visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (BusyLoader != null) BusyLoader.Visibility = visibility;
        if (DownloadBusyLoader != null) DownloadBusyLoader.Visibility = visibility;
    }

    /// <summary>流式下载，限制进度回调频率并复用共享 HttpClient。onProgress 在后台线程回调，更新界面需切回 UI 线程。</summary>
    private static async Task DownloadFileAsync(string url, string destination,
        Action<long, long>? onProgress = null, CancellationToken ct = default)
    {
        using var response = await DownloadHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength ?? 0;

        // 用数组池复用缓冲区：80KB 落在大对象堆，频繁下载会造成 LOH 碎片
        var buffer = ArrayPool<byte>.Shared.Rent(AppInfo.DownloadBufferSize);
        try
        {
            await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
            long downloaded = 0;
            long lastReported = -1024 * 1024;
            int read;
            while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                downloaded += read;
                if (downloaded - lastReported >= 512 * 1024 || downloaded == total)
                {
                    onProgress?.Invoke(downloaded, total);
                    lastReported = downloaded;
                }
            }
            onProgress?.Invoke(downloaded, total);
        }
        catch
        {
            // 下载中断时删除不完整文件，避免被当成有效资源复用
            TryDeleteFile(destination);
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
