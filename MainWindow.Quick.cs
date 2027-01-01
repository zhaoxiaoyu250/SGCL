using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CmlLib.Core.Auth;
using ShiningGlowCraftLauncher.Services;

namespace ShiningGlowCraftLauncher;

/// <summary>
/// 主页「快速启动」面板：列出 游戏目录\saves\ 下的世界存档与最近游玩的服务器，
/// 点击条目后用主页当前选中版本启动游戏，并通过 CmlLib 的
/// MLaunchOption.QuickPlaySingleplayer（世界文件夹名）/ QuickPlayMultiplayer（ip:port）
/// 让游戏直接进入。QuickPlay 需要游戏版本 ≥ 1.19.1，低版本提示后照常启动。
/// </summary>
public partial class MainWindow
{
    /// <summary>面板行数据：世界 / 服务器共用字段（Name 主行、Sub 副行、TimeText 右侧时间徽章）。</summary>
    private sealed class QuickWorldRow
    {
        public string Name { get; init; } = "";
        public string Sub { get; init; } = "";
        public string TimeText { get; init; } = "";
        public string FolderName { get; init; } = "";
    }

    private sealed class QuickServerRow
    {
        public string Name { get; init; } = "";
        public string Sub { get; init; } = "";
        public string TimeText { get; init; } = "";
        public string Ip { get; init; } = "";
        public int Port { get; init; } = 25565;
    }

    // ===================== 面板开关与刷新 =====================

    private void BtnQuickLaunch_Click(object sender, RoutedEventArgs e)
    {
        if (PopupQuick.IsOpen)
        {
            PopupQuick.IsOpen = false;
            return;
        }
        RefreshQuickPanel();
        PopupQuick.IsOpen = true;
    }

    /// <summary>每次打开面板都重新扫描：世界与服务器记录都可能在上次游戏后被更新。</summary>
    private void RefreshQuickPanel()
    {
        try
        {
            var worlds = WorldInfo.ScanAll(_config.GamePath);
            var rows = new List<QuickWorldRow>(worlds.Count);
            foreach (var w in worlds)
                rows.Add(new QuickWorldRow
                {
                    Name = w.DisplayName,
                    Sub = "模式：" + w.GameTypeText,
                    TimeText = w.LastPlayedText,
                    FolderName = w.FolderName
                });
            LstQuickWorlds.ItemsSource = rows;
            TxtQuickWorldsEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch
        {
            // 扫描异常不弹窗：显示空态提示即可
            LstQuickWorlds.ItemsSource = null;
            TxtQuickWorldsEmpty.Visibility = Visibility.Visible;
        }

        try
        {
            var servers = RecentServers.Load();
            var rows = new List<QuickServerRow>(servers.Count);
            foreach (var s in servers)
                rows.Add(new QuickServerRow
                {
                    Name = string.IsNullOrWhiteSpace(s.Name) ? s.Address : s.Name,
                    Sub = s.Address,
                    TimeText = WorldInfo.FormatRelative(s.LastPlayed),
                    Ip = s.Ip,
                    Port = s.Port
                });
            LstQuickServers.ItemsSource = rows;
            TxtQuickServersEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch
        {
            LstQuickServers.ItemsSource = null;
            TxtQuickServersEmpty.Visibility = Visibility.Visible;
        }
    }

    // ===================== 条目点击 =====================

    private async void LstQuickWorlds_Click(object sender, MouseButtonEventArgs e)
    {
        var row = GetClickedRow<QuickWorldRow>(LstQuickWorlds, e);
        if (row == null) return;
        await QuickLaunchAsync(row.FolderName, null, null, 0);
    }

    private async void LstQuickServers_Click(object sender, MouseButtonEventArgs e)
    {
        var row = GetClickedRow<QuickServerRow>(LstQuickServers, e);
        if (row == null) return;
        await QuickLaunchAsync(null, row.Name, row.Ip, row.Port);
    }

    /// <summary>从点击位置向上找 ListBoxItem 容器取行数据：点列表空白处不会误启动上一次选中的条目。</summary>
    private static T? GetClickedRow<T>(ListBox list, MouseButtonEventArgs e) where T : class
    {
        var node = e.OriginalSource as DependencyObject;
        while (node != null)
        {
            if (ReferenceEquals(node, list)) return null;
            if (node is ListBoxItem item) return item.DataContext as T;
            node = node is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }
        return null;
    }

    // ===================== 启动（与主页 BtnLaunch_Click 相同流程，额外设置 QuickPlay） =====================

    /// <summary>快速启动进行中：_gameProcess 要等进程创建后才赋值，这里先挡住重复点击。</summary>
    private bool _quickLaunching;

    /// <summary>worldFolder 与 serverIp 二选一：分别走 QuickPlaySingleplayer / QuickPlayMultiplayer。</summary>
    private async Task QuickLaunchAsync(string? worldFolder, string? serverName, string? serverIp, int serverPort)
    {
        if (_quickLaunching) return;
        if (_gameProcess is { HasExited: false })
        {
            ThemedMsg.Show("游戏正在运行，请先退出游戏再使用快速启动。", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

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

        PopupQuick.IsOpen = false;

        // QuickPlay 需要 1.19.1+：低版本不设置属性，照常启动并提示手动选择
        var quickOk = VersionSupportsQuickPlay(version);
        if (!quickOk)
        {
            ThemedMsg.Show("该版本不支持快速进入，将从游戏内手动选择", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }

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
            _quickLaunching = true;
            BtnQuickLaunch.IsEnabled = false;
            var ready = _launchService.IsVersionReady(version);
            SetStatus(!string.IsNullOrEmpty(worldFolder)
                ? $"正在启动 {version}，进入世界 {worldFolder}..."
                : $"正在启动 {version}，直连 {serverIp}:{serverPort}…");
            SetBusy(true);

            var session = _config.OfflineMode
                ? MSession.CreateOfflineSession(string.IsNullOrWhiteSpace(_config.LastUsername) ? "Player" : _config.LastUsername)
                : _session;

            var option = LaunchService.BuildLaunchOption(
                session, ram, java,
                BuildEffectiveJvmArgs(),
                _config.WindowWidth,
                _config.WindowHeight,
                _config.FullScreen);

            if (quickOk)
            {
                if (!string.IsNullOrEmpty(worldFolder))
                    option.QuickPlaySingleplayer = worldFolder;
                else if (!string.IsNullOrEmpty(serverIp))
                {
                    // CmlLib 用 ServerIp/ServerPort 生成 --quickPlayMultiplayer（无独立属性）
                    option.ServerIp = serverIp;
                    option.ServerPort = serverPort;
                }
            }
            if (!string.IsNullOrEmpty(serverIp))
                RecentServers.Record(serverName ?? serverIp, serverIp, serverPort);

            var process = await _launchService.LaunchAsync(version, option, installIfNeeded: !ready);
            if (process == null)
            {
                SetStatus("启动失败：未能创建游戏进程");
                return;
            }

            // 与主页一致：部分 CmlLib 版本返回“已构建但未启动”的 Process，这里兜底启动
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
                if (ReferenceEquals(_gameProcess, process)) _gameProcess = null;
                process?.Dispose();
                BtnLaunch.IsEnabled = _gameProcess is not { HasExited: false };
                BtnQuickLaunch.IsEnabled = _gameProcess is not { HasExited: false };
            });

            SetStatus($"正在启动 {version}...");
            await Task.Delay(1500);
            if (!process.HasExited)
            {
                SetStatus($"游戏已启动（{version}）");
                if (_config.QuitAfterLaunch)
                {
                    await Task.Delay(800);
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
            _quickLaunching = false;
            // 游戏运行期间保持禁用，进程退出回调里恢复
            BtnQuickLaunch.IsEnabled = _gameProcess is not { HasExited: false };
            SetBusy(false);
        }
    }

    // ===================== 版本判定 =====================

    private static readonly Regex QuickPlayVersionRegex =
        new(@"^(\d+)\.(\d+)(?:\.(\d+))?", RegexOptions.Compiled);

    /// <summary>
    /// 判断版本是否支持 QuickPlay（≥ 1.19.1）。主页显示名通常已是游戏版本号
    /// （加载器版本如 "fabric-loader-0.20.1-1.20.1" 已在 GetSelectableVersions 里提取为 "1.20.1"）；
    /// 解析不出数字版本号（快照 / 愚人节版本等）时按不支持处理，宁可手动选择也不传错参数。
    /// </summary>
    private static bool VersionSupportsQuickPlay(string displayVersion)
    {
        try
        {
            var v = (displayVersion ?? "").Trim();
            var m = QuickPlayVersionRegex.Match(v);
            if (!m.Success)
            {
                // 兜底：从最后一段里找版本号（如 "1.20.1-Fabric-0.15.6" 这类命名）
                var lastDash = v.LastIndexOf('-');
                if (lastDash >= 0) m = QuickPlayVersionRegex.Match(v[(lastDash + 1)..]);
                if (!m.Success) return false;
            }
            var major = int.Parse(m.Groups[1].Value);
            var minor = int.Parse(m.Groups[2].Value);
            var patch = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0;
            if (major != 1) return major > 1;   // 新版年份式版本号（如 26.x）都支持
            if (minor != 19) return minor > 19;
            return patch >= 1;
        }
        catch { return false; }
    }
}
