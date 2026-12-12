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
    private FrameworkElement[] NavPages => _navPages ??= new[] { Page_Launch, Page_Download, Page_Settings, Page_More };
    private Button[]? _navButtons;
    private Button[] NavButtons => _navButtons ??= new[] { BtnNavLaunch, BtnNavDownload, BtnNavSettings, BtnNavMore };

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
        ApplySessionToUI();

        PlaySplashAnimation();

        SourceInitialized += MainWindow_SourceInitialized;

        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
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
        // 镐子挥动动画（PCL 风格加载动画）
        if (SplashPickaxeRotate != null)
        {
            var swing = new DoubleAnimation(-22, 26, TimeSpan.FromMilliseconds(SplashSwingMs))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut }
            };
            SplashPickaxeRotate.BeginAnimation(RotateTransform.AngleProperty, swing);
        }

        var fadeOut = new DoubleAnimation(0, TimeSpan.FromMilliseconds(SplashFadeMs))
        {
            BeginTime = TimeSpan.FromMilliseconds(SplashStartDelayMs)
        };
        var moveUp = new ThicknessAnimation
        {
            From = new Thickness(0, 20, 0, -20),
            To = new Thickness(0),
            Duration = TimeSpan.FromMilliseconds(SplashFadeMs),
            BeginTime = TimeSpan.FromMilliseconds(SplashStartDelayMs)
        };
        fadeOut.Completed += (_, _) =>
        {
            SplashOverlay.Visibility = Visibility.Collapsed;
            SplashPickaxeRotate?.BeginAnimation(RotateTransform.AngleProperty, null);
            _ = RefreshLocalVersionsAsync();
            _ = LoadOnlineVersionsAsync();
        };
        SplashOverlay.BeginAnimation(OpacityProperty, fadeOut);
        MainContentArea.BeginAnimation(MarginProperty, moveUp);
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

    private void OnAnyButtonEnter(object sender, MouseEventArgs e)
    {
        var b = FindAncestorButton(e.OriginalSource as DependencyObject);
        if (b is not null && b.IsEnabled) UiAnimations.HoverLift(b);
    }

    private void OnAnyButtonLeave(object sender, MouseEventArgs e)
    {
        var b = FindAncestorButton(e.OriginalSource as DependencyObject);
        if (b is not null) UiAnimations.HoverReset(b);
    }

    private void OnAnyButtonDown(object sender, MouseButtonEventArgs e)
    {
        var b = FindAncestorButton(e.OriginalSource as DependencyObject);
        if (b is not null && b.IsEnabled) UiAnimations.PressDown(b);
    }

    private void OnAnyButtonUp(object sender, MouseButtonEventArgs e)
    {
        var b = FindAncestorButton(e.OriginalSource as DependencyObject);
        if (b is null || !b.IsEnabled) return;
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

        // 内容区入场动画
        UiAnimations.ContentEnter(MainContentArea);

        // 不铺满屏幕：把窗口限制在工作区内，并确保不是最大化状态
        WindowState = WindowState.Normal;
        var workArea = SystemParameters.WorkArea;
        if (Width > workArea.Width * 0.92)
            Width = Math.Max(MinWidth, workArea.Width * 0.9);
        if (Height > workArea.Height * 0.9)
            Height = Math.Max(MinHeight, workArea.Height * 0.86);

        // 布局完成后把导航胶囊对准「启动」，避免初始位置停在 X=0
        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            AnimateNavIndicator(BtnNavLaunch, false);
            SyncVanillaFilterPill(false);
        }), System.Windows.Threading.DispatcherPriority.Loaded);

        // 启动时尝试用已缓存账号静默登录微软（不弹窗）
        if (_config.IsMicrosoftLoggedIn)
        {
            try
            {
                var s = await _launchService.TrySilentMicrosoftLoginAsync();
                if (s != null) { _session = s; ApplySessionToUI(); }
            }
            catch { /* 忽略，用户可手动重新登录 */ }
        }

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
                MessageBox.Show($"命令行指定的版本「{cliVersion}」未安装。", "未找到版本",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    private void DetectSystemMemory()
    {
        var (totalMb, maxAllowedMb) = MemoryDetector.Detect();
        if (totalMb > 0)
        {
            SliderGlobalRam.Maximum = maxAllowedMb;
            SliderVSettingsRam.Maximum = maxAllowedMb;
            TxtGlobalMemoryInfo.Text = $"系统总内存：{totalMb} MB　|　建议上限：{maxAllowedMb} MB";
        }
        else
        {
            TxtGlobalMemoryInfo.Text = "无法检测系统内存，使用默认设置";
        }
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
        ChkEnableAnimations.IsChecked = _config.EnableAnimations;
        ChkUseOnlineAvatar.IsChecked = _config.UseOnlineAvatar;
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
        _config.ModSort = (CmbModSort.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "relevance";
        _config.EnableAnimations = ChkEnableAnimations.IsChecked == true;
        _config.UseOnlineAvatar = ChkUseOnlineAvatar.IsChecked == true;
        _config.QuitAfterLaunch = ChkQuitAfterLaunch.IsChecked == true;
        _config.OfflineMode = ChkOfflineMode.IsChecked == true;
        _animationsEnabled = _config.EnableAnimations;
        Controls.PickaxeLoader.AnimationsEnabled = _animationsEnabled;
        UiAnimations.Enabled = _animationsEnabled;
        _config.LastUsername = _session.Username ?? "";
        ConfigService.SaveGlobal(_config);
        _launchService.Configure(_config.GamePath, _config.DownloadSource, _config.MaxDownloadThreads);
    }

    // ===================== 页面导航 =====================

    private int _currentPageIndex = 0;
    private FrameworkElement? _currentPage;

    private FrameworkElement[]? _allPages;
    private FrameworkElement[] AllPages => _allPages ??=
        new[] { Page_Launch, Page_Download, Page_Settings, Page_More, Page_VersionSettings, Page_ModDetail };

    private FrameworkElement? FindVisiblePage() => AllPages.FirstOrDefault(p => p.Visibility == Visibility.Visible);

    private void ShowPage(FrameworkElement page, int? pageIndex = null)
    {
        // 已经停留在当前页：不重复触发切换动画
        if (page == _currentPage) return;

        var index = pageIndex ?? PageIndex(page);
        var direction = index >= _currentPageIndex ? 1 : -1;
        var oldPage = _currentPage ?? FindVisiblePage();

        _currentPage = page;
        _currentPageIndex = index;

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
    }

    private int PageIndex(FrameworkElement page)
    {
        if (page == Page_Launch) return 0;
        if (page == Page_Download) return 1;
        if (page == Page_Settings) return 2;
        if (page == Page_More) return 3;
        return 4;
    }

    private void Nav_Launch_Click(object sender, RoutedEventArgs e)
    {
        ShowPage(Page_Launch, 0);
        AnimateNavIndicator(BtnNavLaunch);
    }

    private void Nav_Download_Click(object sender, RoutedEventArgs e)
    {
        ShowPage(Page_Download, 1);
        AnimateNavIndicator(BtnNavDownload);
        // 下载页刚从隐藏变为可见，等布局完成后再把胶囊对准当前选中项
        Dispatcher.BeginInvoke(new Action(() =>
        {
            SyncVanillaFilterPill(false);
            SyncDownloadCategoryPill(false);
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void Nav_Settings_Click(object sender, RoutedEventArgs e)
    {
        ShowPage(Page_Settings, 2);
        AnimateNavIndicator(BtnNavSettings);
        Dispatcher.BeginInvoke(new Action(() => SyncSettingsTabPill(false)),
            System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void Nav_More_Click(object sender, RoutedEventArgs e)
    {
        ShowPage(Page_More, 3);
        AnimateNavIndicator(BtnNavMore);
        UpdateSocialDetection();
        FadeInContent(Page_More, 10);
    }

    private void ResyncNavPill()
    {
        Button? target = _currentPageIndex switch
        {
            0 => BtnNavLaunch,
            1 => BtnNavDownload,
            2 => BtnNavSettings,
            3 => BtnNavMore,
            _ => null
        };
        if (target != null) AnimateNavIndicator(target, false);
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
            MessageBox.Show($"打开{name}失败：{ex.Message}", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            SetStatus($"打开{name}失败");
        }
    }

    /// <summary>顶部导航的白色胶囊滑到当前按钮（PCL 风格）。</summary>
    private void AnimateNavIndicator(Button? button, bool animate = true)
    {
        if (button == null || NavPill == null || NavHost == null) return;
        try
        {
            var point = button.TranslatePoint(new Point(0, 0), NavHost);
            double targetX = point.X;
            double targetWidth = button.ActualWidth;
            if (targetWidth <= 0) return;

            if (!animate || !_animationsEnabled)
            {
                NavPill.Width = targetWidth;
                NavPillTransform.X = targetX;
                return;
            }

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            NavPill.BeginAnimation(WidthProperty, new DoubleAnimation(NavPill.ActualWidth, targetWidth,
                TimeSpan.FromMilliseconds(240)) { EasingFunction = ease });
            NavPillTransform.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(NavPillTransform.X, targetX, TimeSpan.FromMilliseconds(240))
                { EasingFunction = ease });
        }
        catch { /* 布局未完成时忽略 */ }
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

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && e.Key is >= Key.D1 and <= Key.D4)
        {
            var index = e.Key - Key.D1;
            ShowPage(NavPages[index], index);
            AnimateNavIndicator(NavButtons[index]);
            if (index == 3) UpdateSocialDetection();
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

        if (e.Key == Key.Escape && !ReferenceEquals(Keyboard.FocusedElement, TxtUsername))
        {
            if (Page_ModDetail.IsVisible) ShowPage(Page_Download);
            else if (Page_VersionSettings.IsVisible) ShowPage(Page_Launch);
            else return;
            e.Handled = true;
        }
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_gameProcess != null && !_gameProcess.HasExited)
        {
            var r = MessageBox.Show("游戏正在运行，关闭启动器将终止游戏进程。确定关闭吗？",
                "确认关闭", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) { e.Cancel = true; return; }
            try { _gameProcess.Kill(); } catch { }
        }
        _gameProcess?.Dispose();
        _gameProcess = null;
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

    private async void BtnMicrosoftLogin_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SetStatus("正在打开微软登录窗口...");
            SetBusy(true);

            var session = await _launchService.LoginMicrosoftAsync();
            if (session != null)
            {
                _session = session;
                _config.IsMicrosoftLoggedIn = true;
                _config.LastUsername = session.Username ?? "";
                ConfigService.SaveGlobal(_config);
                ApplySessionToUI();
                SetStatus($"登录成功：{session.Username}");
                MessageBox.Show($"微软账号登录成功：{session.Username}", "登录成功",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            var detail = LaunchService.DescribeLoginException(ex);
            var r = MessageBox.Show(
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
                        _session = session;
                        _config.IsMicrosoftLoggedIn = true;
                        _config.LastUsername = session.Username ?? "";
                        ConfigService.SaveGlobal(_config);
                        ApplySessionToUI();
                        SetStatus($"登录成功：{session.Username}");
                    }
                }
                catch (Exception retryEx)
                {
                    MessageBox.Show(LaunchService.DescribeLoginException(retryEx), "仍然登录失败",
                        MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            SetStatus("微软登录失败");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void BtnClearMsCache_Click(object sender, RoutedEventArgs e)
    {
        var r = MessageBox.Show("将清除本启动器保存的微软账号缓存（不会影响你的微软账号本身）。继续吗？",
            "确认", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r != MessageBoxResult.Yes) return;

        try
        {
            await _launchService.ClearMicrosoftAccountAsync();
            _config.IsMicrosoftLoggedIn = false;
            ConfigService.SaveGlobal(_config);
            SetStatus("已清除微软登录缓存");
            MessageBox.Show("已清除微软登录缓存，请重新登录。", "完成",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"清除失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnOfflineLogin_Click(object sender, RoutedEventArgs e)
    {
        EditNameMode.Visibility = Visibility.Visible;
        DisplayNameMode.Visibility = Visibility.Collapsed;
        // 已保存过名字才预填；首次启动保持空白
        TxtUsername.Text = _config.LastUsername ?? "";
        TxtUsername.Focus();
        TxtUsername.SelectAll();
    }

    private void BtnConfirmName_Click(object sender, RoutedEventArgs e)
    {
        var name = TxtUsername.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            MessageBox.Show("请输入有效的离线用户名", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _session = MSession.CreateOfflineSession(name);
        _config.IsMicrosoftLoggedIn = false;
        _config.LastUsername = name;
        ConfigService.SaveGlobal(_config);
        ApplySessionToUI();
    }

    private void TxtUsername_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            BtnConfirmName_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ApplySessionToUI();
            e.Handled = true;
        }
    }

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

    private void DisplayNameMode_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_config.IsMicrosoftLoggedIn)
        {
            EditNameMode.Visibility = Visibility.Visible;
            DisplayNameMode.Visibility = Visibility.Collapsed;
            TxtUsername.Text = _config.LastUsername ?? "";
            TxtUsername.Focus();
            TxtUsername.SelectAll();
        }
    }

    private static readonly Dictionary<string, BitmapImage> AvatarCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, BitmapImage> IconCache = new(StringComparer.OrdinalIgnoreCase);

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

    /// <summary>
    /// 异步加载头像：优先本地缓存，其次（仅在用户允许在线头像时）从 minotar.net 拉取并缓存到本地。
    /// 用户关闭在线头像或加载失败时使用内置占位图，不外联。
    /// </summary>
    private async void LoadAvatarAsync(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) name = "Steve";

        if (AvatarCache.TryGetValue(name, out var cached))
        {
            ImgAvatar.Source = cached;
            return;
        }

        var local = TryLoadCachedAvatar(name);
        if (local != null)
        {
            AvatarCache[name] = local;
            ImgAvatar.Source = local;
            return;
        }

        if (!_config.UseOnlineAvatar)
        {
            ImgAvatar.Source = DefaultAvatar;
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
            await Dispatcher.InvokeAsync(() => ImgAvatar.Source = bmp);
        }
        catch
        {
            // 头像加载失败不影响使用：显示占位图
            await Dispatcher.InvokeAsync(() => ImgAvatar.Source = DefaultAvatar);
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

    private void ApplySessionToUI()
    {
        // 首次启动没有保存过名字：显示空白输入框，不预填 Steve
        if (!_config.IsMicrosoftLoggedIn && string.IsNullOrWhiteSpace(_config.LastUsername))
        {
            EditNameMode.Visibility = Visibility.Visible;
            DisplayNameMode.Visibility = Visibility.Collapsed;
            TxtUsername.Text = "";
            LoadAvatarAsync("Steve");
            return;
        }

        var name = string.IsNullOrWhiteSpace(_session.Username) ? _config.LastUsername : _session.Username!;
        // 名字显示在 DisplayNameMode 文本块上（原来错误地写进了版本控件，导致看不到名字）
        DisplayNameMode.Text = name;
        EditNameMode.Visibility = Visibility.Collapsed;
        DisplayNameMode.Visibility = Visibility.Visible;
        LoadAvatarAsync(name);
    }

    // ===================== 启动游戏 =====================

    private async void BtnLaunch_Click(object sender, RoutedEventArgs e)
    {
        var version = CmbLocalVersions.SelectedItem?.ToString();
        if (string.IsNullOrEmpty(version))
        {
            MessageBox.Show("未找到游戏版本，请先到「下载」页安装一个版本", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!_config.IsMicrosoftLoggedIn && string.IsNullOrWhiteSpace(_config.LastUsername))
        {
            EditNameMode.Visibility = Visibility.Visible;
            DisplayNameMode.Visibility = Visibility.Collapsed;
            TxtUsername.Text = "";
            TxtUsername.Focus();
            MessageBox.Show("请先在右上角输入玩家名，再启动游戏。", "还没有玩家名",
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
                if (MessageBox.Show($"游戏目录所在磁盘剩余空间不足 6 GB，可能无法完成下载。\n立即启动可能失败，是否仍要继续？",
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
                _gameProcess = null;
                process?.Dispose();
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
                    Application.Current.Shutdown();
                }
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"启动失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            SetStatus("启动失败");
        }
        finally
        {
            BtnLaunch.IsEnabled = true;
            SetBusy(false);
        }
    }

    /// <summary>展示崩溃诊断结果；有日志时可直接跳转到日志目录。</summary>
    private void ShowCrashDialog(string version, int exitCode, CrashReport report)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"版本 {version} 异常退出（退出码 {exitCode}）。");
        sb.AppendLine();
        foreach (var f in report.Findings)
        {
            sb.AppendLine($"● {f.Title}");
            sb.AppendLine("  " + f.Suggestion);
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(report.Excerpt))
        {
            sb.AppendLine("日志关键行：");
            var excerpt = report.Excerpt.Length > 320 ? report.Excerpt[..320] + "…" : report.Excerpt;
            sb.AppendLine(excerpt);
        }

        var logDir = report.CrashReportPath != null
            ? Path.GetDirectoryName(report.CrashReportPath)
            : report.LogPath != null ? Path.GetDirectoryName(report.LogPath) : null;

        if (logDir == null)
        {
            MessageBox.Show(sb.ToString(), "启动失败诊断", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        sb.AppendLine();
        sb.AppendLine("是否打开日志所在文件夹？");
        if (MessageBox.Show(sb.ToString(), "启动失败诊断", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            OpenFolder(logDir!);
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

    /// <summary>批量检查 Mod 更新：计算本地 SHA-1 → 查询 Modrinth → 逐项确认下载替换。</summary>
    private async void BtnCheckModUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_managingVersion)) return;
        var modsDir = ResolveManagingModsDir();
        if (!Directory.Exists(modsDir))
        {
            MessageBox.Show("当前版本还没有 Mod 目录。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var jars = Directory.GetFiles(modsDir, "*.jar")
            .Where(f => !f.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (jars.Count == 0)
        {
            MessageBox.Show("没有启用的 Mod 可供检查。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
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
                MessageBox.Show("没有发现可更新的 Mod（仅能识别来自 Modrinth 的 Mod）。",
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

            if (MessageBox.Show(sb.ToString(), "发现更新", MessageBoxButton.OKCancel, MessageBoxImage.Question)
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

                    File.Move(u.LocalFile, Path.Combine(backupDir, Path.GetFileName(u.LocalFile)), true);
                    var target = Path.Combine(modsDir, string.IsNullOrWhiteSpace(u.FileName)
                        ? Path.GetFileName(u.LocalFile) : u.FileName);
                    // 若新文件名与原文件相同，就直接覆盖原路径
                    if (File.Exists(target)) File.Delete(target);
                    await File.WriteAllBytesAsync(target, bytes);
                    ok++;
                }
                catch { failed++; }
            }

            LoadVersionMods();
            SetStatus($"Mod 更新完成：成功 {ok} 个，失败 {failed} 个");
            MessageBox.Show($"更新完成。\n成功 {ok} 个，失败 {failed} 个。\n旧文件已备份到：\n{backupDir}",
                "更新结果", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            SetBusy(false);
            MessageBox.Show($"检查更新失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnOpenVersionSettings_Click(object sender, RoutedEventArgs e)    {
        var version = CmbLocalVersions.SelectedItem?.ToString();
        if (string.IsNullOrEmpty(version))
        {
            MessageBox.Show("请先选择一个版本", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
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
            CmbLocalVersions.Items.Clear();
            var versions = _launchService.GetLocalVersions();
            foreach (var v in versions)
            {
                CmbLocalVersions.Items.Add(v);
                _installedVersionsCache.Add(v);
            }
            if (!string.IsNullOrEmpty(previous) && CmbLocalVersions.Items.Contains(previous))
                CmbLocalVersions.SelectedItem = previous;

            RebuildModGameVersionFilter();
            UpdateVersionSelector();
            SetStatus(versions.Length == 0
                ? "未找到本地版本，请到「下载」页安装一个版本"
                : $"已加载 {versions.Length} 个本地版本");
            foreach (var item in _allOnlineVersions)
                item.IsInstalled = _installedVersionsCache.Contains(item.Name);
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
            LstWorlds.Items.Add(new NamedPathItem { Name = "还没有世界存档", Path = "可点击上方导入 ZIP 世界压缩包" });
            return;
        }
        try
        {
            foreach (var dir in Directory.GetDirectories(saves).OrderByDescending(Directory.GetLastWriteTime))
            {
                LstWorlds.Items.Add(new NamedPathItem
                {
                    Name = Path.GetFileName(dir),
                    Path = dir
                });
            }
            if (LstWorlds.Items.Count == 0)
                LstWorlds.Items.Add(new NamedPathItem { Name = "还没有世界存档", Path = "可点击上方导入 ZIP 世界压缩包" });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"读取世界列表失败：{ex.Message}", "提示",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnRefreshWorlds_Click(object sender, RoutedEventArgs e) => LoadWorldList();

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
                MessageBox.Show("这个压缩包里没有找到 level.dat，可能不是有效的世界存档。", "导入失败",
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
            MessageBox.Show($"世界已导入到：\n{target}", "导入成功",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"导入世界失败：{ex.Message}", "错误",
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
                MessageBox.Show("这个压缩包不是可识别的整合包（缺少 modrinth.index.json 或 manifest.json）。",
                    "导入失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (string.IsNullOrWhiteSpace(baseVersion)
                || !Directory.Exists(Path.Combine(versionsDir, baseVersion)))
            {
                MessageBox.Show(
                    $"整合包需要的基础版本「{baseVersion ?? "未知"}」尚未安装。\n\n" +
                    $"请先在「下载 → 原版游戏」安装 {baseVersion}，再回来导入整合包。",
                    "缺少基础版本", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var safeName = SanitizeName(packName);
            // 导入前先确认：创建的是独立版本目录，会占用额外磁盘空间
            var confirm = MessageBox.Show(
                $"整合包：{packName}\n基础版本：{baseVersion}\n待下载文件：{files.Count} 个\n\n" +
                $"将新建独立版本「{safeName}」并导入配置与 Mod，是否继续？",
                "确认导入整合包", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.OK) return;

            var target = Path.Combine(versionsDir, safeName);
            int index = 2;
            while (Directory.Exists(target))
                target = Path.Combine(versionsDir, $"{safeName} ({index++})");
            var newName = Path.GetFileName(target);
            Directory.CreateDirectory(target);

            // 复制基础版本的 json / jar，并改成新版本名
            var baseJson = Path.Combine(versionsDir, baseVersion, baseVersion + ".json");
            var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(baseJson))
                       as System.Text.Json.Nodes.JsonObject;
            if (node == null) throw new InvalidOperationException("基础版本的 json 无法解析");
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
                        continue; // 防路径穿越与同前缀兄弟目录误判
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                        var bytes = await http.GetByteArrayAsync(url).ConfigureAwait(false);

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

                        await File.WriteAllBytesAsync(dest, bytes).ConfigureAwait(false);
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
            MessageBox.Show($"整合包「{packName}」已导入为新版本：\n{newName}\n\n可直接在主页选择该版本启动。{warning}",
                failedDownloads > 0 ? "导入完成（有警告）" : "导入成功", MessageBoxButton.OK,
                failedDownloads > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"导入整合包失败：{ex.Message}", "错误",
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
            foreach (var v in versions)
            {
                _allOnlineVersions.Add(new OnlineVersionItem
                {
                    Name = v.Name ?? "",
                    Type = v.Type ?? "",
                    IsInstalled = _installedVersionsCache.Contains(v.Name ?? "")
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
            MessageBox.Show($"刷新版本列表失败：{ex.Message}", "提示",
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
            BtnLoadMoreMods.Visibility = Visibility.Collapsed;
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
            MessageBox.Show($"加载失败：{ex.Message}\n\n请检查网络连接后重试。", "错误",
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

    /// <summary>加载下一页并追加到列表。</summary>
    private async Task LoadMoreModrinthAsync()
    {
        if (_modLoading) return;
        try
        {
            _modLoading = true;
            BtnSearchMods.IsEnabled = false;
            BtnLoadMoreMods.IsEnabled = false;
            BtnLoadMoreMods.Visibility = Visibility.Collapsed;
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
            MessageBox.Show($"加载更多失败：{ex.Message}", "错误",
                MessageBoxButton.OK, MessageBoxImage.Error);
            UpdateModResultCount();
        }
        finally
        {
            _modLoading = false;
            BtnSearchMods.IsEnabled = true;
            BtnLoadMoreMods.IsEnabled = true;
            ModBusyLoader.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateModResultCount()
    {
        var shown = Math.Max(0, _modOffset);
        TxtModResultCount.Text = _modTotalHits > 0
            ? $"已显示 {shown} / {_modTotalHits} 项"
            : shown > 0 ? $"已显示 {shown} 项" : "";
        BtnLoadMoreMods.Visibility = shown < _modTotalHits ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void BtnLoadMoreMods_Click(object sender, RoutedEventArgs e) => await LoadMoreModrinthAsync();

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
            ? DetectLoader(_installedVersionsCache.OrderByDescending(v => v, StringComparer.OrdinalIgnoreCase).FirstOrDefault() ?? "")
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

        foreach (var v in _installedVersionsCache.OrderByDescending(v => v, StringComparer.OrdinalIgnoreCase))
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
            MessageBox.Show($"加载详情失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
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
                MessageBox.Show("该文件缺少下载地址，无法下载", "提示",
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
                    var r = MessageBox.Show(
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
                    var overwrite = MessageBox.Show($"文件已存在：\n{fileName}\n\n是否覆盖？",
                        "确认覆盖", MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (overwrite != MessageBoxResult.Yes) return;
                }
                await DownloadFileAsync(file.DownloadUrl, dest, (downloaded, total) =>
                {
                    if (total > 0)
                    {
                        SetProgress(downloaded, total);
                        SetStatus($"正在下载 {fileName}：{downloaded / 1024.0 / 1024.0:F1} / {total / 1024.0 / 1024.0:F1} MB");
                    }
                });

                SetStatus($"下载完成：{fileName}");
                if (!string.IsNullOrEmpty(_managingVersion)) LoadVersionMods();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"下载失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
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
        foreach (var v in _installedVersionsCache.OrderByDescending(v => v, StringComparer.OrdinalIgnoreCase))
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
            MessageBox.Show("请先填写保存目录", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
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

            MessageBox.Show("安装程序已启动，请按向导完成安装。\n安装完成后重新打开启动器即可，游戏与配置不会丢失。",
                "检查更新", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            TxtUpdateStatus.Text = $"下载失败：{ex.Message}";
            MessageBox.Show($"下载安装包失败：{ex.Message}", "更新失败", MessageBoxButton.OK, MessageBoxImage.Warning);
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
            MessageBox.Show("出于安全考虑，更新源只支持以 https:// 开头的地址（或本地 version.json 文件路径），不接受 http:// 明文地址。",
                "更新源无效", MessageBoxButton.OK, MessageBoxImage.Warning);
            TxtUpdateSource.Text = _config.UpdateSource;
            return;
        }

        _config.UpdateSource = source;
        SaveGlobalConfig();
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
        if (Application.Current.Resources["ThemeColor"] is Brush theme)
            selected.Foreground = theme;
    }

    /// <summary>筛选胶囊组：只改变文字颜色（背景由滑动胶囊负责）。</summary>
    private static void HighlightFilterText(Button selected, IEnumerable<Button> group)
    {
        foreach (var b in group)
            b.ClearValue(Control.ForegroundProperty);
        if (Application.Current.Resources["ThemeColor"] is Brush theme)
            selected.Foreground = theme;
    }

    private void ThemeColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        var hex = btn.Tag?.ToString();
        if (!string.IsNullOrWhiteSpace(hex))
        {
            ApplyTheme(hex);
            SetStatus($"主题色已切换为 {btn.Content}");
        }
    }

    private void ApplyTheme(string colorHex)
    {
        ThemeService.SaveAndApply(_config, colorHex);
        ConfigService.SaveGlobal(_config);

        // 换肤瞬间的色块光晕反馈
        if (!_animationsEnabled) return;
        var color = (Color)ColorConverter.ConvertFromString(colorHex);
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

    private void ChkUseOnlineAvatar_Click(object sender, RoutedEventArgs e)
    {
        _config.UseOnlineAvatar = ChkUseOnlineAvatar.IsChecked == true;
        ConfigService.SaveGlobal(_config);
        SetStatus(_config.UseOnlineAvatar ? "已开启在线头像" : "已关闭在线头像，使用内置占位图");

        // 立即刷新当前头像显示
        var name = string.IsNullOrWhiteSpace(_session.Username) ? _config.LastUsername : _session.Username;
        if (!string.IsNullOrWhiteSpace(name)) LoadAvatarAsync(name);
    }

    private void BtnSaveGlobalSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(TxtGlobalGamePath.Text))
            {
                MessageBox.Show("请填写有效的 .minecraft 路径", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            SaveGlobalConfig();
            SetStatus("全局设置已保存");
            MessageBox.Show("全局设置已保存", "成功", MessageBoxButton.OK, MessageBoxImage.Information);
            _ = RefreshLocalVersionsAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"保存失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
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
        var r = MessageBox.Show($"将自动下载并安装 Java {major} {hint} (Temurin) 到启动器目录，约 180MB。继续吗？",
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
            MessageBox.Show($"Java {major} 安装完成，已自动填入 Java 路径。", "成功", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Java 下载失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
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
            var dir = _managingVersion != null ? ResolveManagingModsDir() : Path.Combine(_config.GamePath, "mods");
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
        SaveGlobalConfig();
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
        SaveGlobalConfig();
        SetStatus(_config.QuitAfterLaunch ? "将在游戏启动后自动退出启动器" : "游戏启动后保持启动器开启");
    }

    private void ChkOfflineMode_Click(object sender, RoutedEventArgs e)
    {
        _config.OfflineMode = ChkOfflineMode.IsChecked == true;
        SaveGlobalConfig();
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
        SaveGlobalConfig();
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
            MessageBox.Show($"诊断报告已生成：\n{zip}\n\n反馈问题时直接附上这个文件即可（不含账号令牌）。",
                "生成完成", MessageBoxButton.OK, MessageBoxImage.Information);
            OpenFolder(Path.GetDirectoryName(zip)!);
        }
        catch (Exception ex)
        {
            SetBusy(false);
            MessageBox.Show($"生成诊断报告失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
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
            MessageBox.Show("配置清单已导出。", "完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"导出失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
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
            MessageBox.Show($"读取列表失败：{ex.Message}", "提示",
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
            MessageBox.Show($"版本「{_managingVersion}」的设置已保存", "成功",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"保存失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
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
            MessageBox.Show("版本名包含 Windows 不支持的字符，请更换名称。", "无效名称",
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
                MessageBox.Show("该版本名已存在", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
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
            MessageBox.Show($"重命名失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnDeleteVersion_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_managingVersion)) return;

        if (_gameProcess != null && !_gameProcess.HasExited)
        {
            MessageBox.Show("游戏正在运行，请先关闭游戏再删除版本（否则文件被占用会删除失败）。",
                "无法删除", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var version = _managingVersion;
        var dir = Path.Combine(_config.GamePath, "versions", version);
        var r = MessageBox.Show(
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
            MessageBox.Show(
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
                MessageBox.Show($"文件夹不存在：\n{dir}", "提示",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"无法打开文件夹：{ex.Message}", "错误",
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
            MessageBox.Show($"读取 Mod 列表失败：{ex.Message}", "错误",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>切换启用/禁用：通过把文件名在 .jar 与 .jar.disabled 之间重命名实现，不移动文件。</summary>
    private void ToggleSelectedMod()
    {
        if (LstVersionMods.SelectedItem is not ModFileInfo mod || string.IsNullOrEmpty(mod.FullPath))
        {
            MessageBox.Show("请先在列表中选择一个 Mod。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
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
                MessageBox.Show("目标文件名已存在，请先处理重复的 Mod。", "无法切换",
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
            MessageBox.Show($"切换失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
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
            var dir = (_versionConfig.IsVersionIsolated || _config.IsolateAllVersions)
                ? Path.Combine(_config.GamePath, "versions", _managingVersion, "mods")
                : Path.Combine(_config.GamePath, "mods");
            Directory.CreateDirectory(dir);
            var dest = Path.Combine(dir, Path.GetFileName(dlg.FileName));
            if (File.Exists(dest) && MessageBox.Show("同名 Mod 已存在，是否覆盖？", "确认覆盖",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            File.Copy(dlg.FileName, dest, true);
            LoadVersionMods();
            SetStatus($"已安装：{Path.GetFileName(dlg.FileName)}");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"安装失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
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

    /// <summary>流式下载，限制进度回调频率并复用共享 HttpClient。</summary>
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
