using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using CmlLib.Core.Installers;
using Microsoft.Win32;
using ShiningGlowCraftLauncher.Services;

namespace ShiningGlowCraftLauncher.Dialogs;

/// <summary>下载原版游戏弹窗：选择安装目录、加载器（含 Forge/NeoForge 版本）与下载源，并在弹窗内显示进度。</summary>
public partial class DownloadVersionDialog : Window
{
    private readonly LaunchService _service;
    private readonly string _version;
    private readonly int _threads;
    private string _javaPath;
    private CancellationTokenSource? _cts;
    private bool _running;
    private bool _completed;
    private bool _closingConfirmed; // 已确认"取消并关闭"，OnClosing 不再二次询问

    /// <summary>安装完成后的版本名（安装加载器时为加载器版本名）。</summary>
    public string InstalledVersionName { get; private set; } = string.Empty;

    /// <summary>是否至少下载成功了一个版本。</summary>
    public bool Completed => _completed;

    public string InstallDir => TxtInstallDir.Text.Trim();

    public string SelectedLoader =>
        (CmbLoader.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "vanilla";

    public string SelectedLoaderVersion => CmbLoaderVersion?.SelectedItem as string ?? "";

    public DownloadVersionDialog(Window owner, string version, string defaultDir, string defaultSource,
        int threads, LaunchService service, string javaPath)
    {
        InitializeComponent();
        Owner = owner;
        _version = version;
        _threads = Math.Clamp(threads, 1, 128);
        _service = service;
        _javaPath = javaPath ?? "";

        TxtVersion.Text = version;
        TxtInstallDir.Text = defaultDir;

        // 预选下载源
        foreach (var item in CmbSource.Items.OfType<ComboBoxItem>())
        {
            if ((item.Tag?.ToString() ?? "") == defaultSource)
            {
                CmbSource.SelectedItem = item;
                break;
            }
        }
        if (CmbSource.SelectedIndex < 0) CmbSource.SelectedIndex = 0;

        Closing += OnClosing;

        // Win11 原生圆角 + 打开淡入动画
        SourceInitialized += (_, _) => ApplyRoundedCorners();
        Loaded += (_, _) =>
        {
            Opacity = 0;
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
        };
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private void ApplyRoundedCorners()
    {
        if (Environment.OSVersion.Version.Build < 22000) return; // Win11 以下无系统圆角
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int preference = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(hwnd, 33, ref preference, sizeof(int));
        }
        catch { /* 不支持则忽略 */ }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void BtnBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "选择游戏安装目录",
            InitialDirectory = Directory.Exists(TxtInstallDir.Text) ? TxtInstallDir.Text : ""
        };
        if (dlg.ShowDialog(this) == true)
            TxtInstallDir.Text = dlg.FolderName;
    }

    private void CmbLoader_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HintBox is null || TxtHint is null) return;
        var loader = SelectedLoader;
        string hint = loader switch
        {
            "fabric" => "Fabric 会自动安装最新版；需要 Java 17 以上。",
            "quilt" => "Quilt 会自动安装；部分旧版本可能没有可用的 Quilt 安装包。",
            "forge" => "Forge 会自动安装（使用官方安装器）；旧版本需要 Java 8，新版本需要 Java 17+。",
            "neoforge" => "NeoForge 会自动安装（使用官方安装器）；仅支持 1.20.2 及以上版本。",
            _ => ""
        };
        TxtHint.Text = hint;
        HintBox.Visibility = string.IsNullOrEmpty(hint) ? Visibility.Collapsed : Visibility.Visible;

        _ = LoadLoaderVersionsAsync(loader);
    }

    /// <summary>Forge/NeoForge 切换时拉取该 MC 版本可用的加载器版本。</summary>
    private async Task LoadLoaderVersionsAsync(string loader)
    {
        if (CmbLoaderVersion is null || LoaderVersionPanel is null) return;

        CmbLoaderVersion.Items.Clear();
        if (loader is not ("forge" or "neoforge"))
        {
            LoaderVersionPanel.Visibility = Visibility.Collapsed;
            LoaderFetchBusy.Visibility = Visibility.Collapsed;
            return;
        }

        LoaderVersionPanel.Visibility = Visibility.Visible;
        LoaderFetchBusy.Visibility = Visibility.Visible;
        CmbLoaderVersion.IsEnabled = false;
        CmbLoaderVersion.Items.Add("正在获取版本列表...");
        CmbLoaderVersion.SelectedIndex = 0;

        try
        {
            var useMirror = ((CmbSource.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "official") == "bmclapi";
            var list = loader == "forge"
                ? await LoaderService.GetForgeVersionsAsync(_version, useMirror)
                : await LoaderService.GetNeoForgeVersionsAsync(_version);

            // 用户在等待期间又切换了加载器，丢弃旧结果
            if (SelectedLoader != loader) return;

            CmbLoaderVersion.Items.Clear();
            if (list.Count == 0)
            {
                CmbLoaderVersion.Items.Add(loader == "neoforge" && _version == "1.20.1"
                    ? "1.20.1 无 NeoForge，请改用 Forge"
                    : "没有可用的版本");
                CmbLoaderVersion.SelectedIndex = 0;
                TxtHint.Text = loader == "neoforge" && _version == "1.20.1"
                    ? "NeoForge 从 1.20.2 才开始提供，1.20.1 请选择 Forge。"
                    : $"没有查询到 {_version} 可用的 {loader} 版本，可能尚未发布。";
                HintBox.Visibility = Visibility.Visible;
                return;
            }

            foreach (var v in list) CmbLoaderVersion.Items.Add(v);
            CmbLoaderVersion.SelectedIndex = 0;
            CmbLoaderVersion.IsEnabled = true;
            TxtHint.Text = $"将自动安装 {loader} {list[0]}（共 {list.Count} 个版本可选）";
            HintBox.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            if (SelectedLoader != loader) return;
            CmbLoaderVersion.Items.Clear();
            CmbLoaderVersion.Items.Add("获取失败，点此重试");
            CmbLoaderVersion.SelectedIndex = 0;
            TxtHint.Text = $"获取加载器版本失败：{ex.Message}";
            HintBox.Visibility = Visibility.Visible;
        }
        finally
        {
            LoaderFetchBusy.Visibility = Visibility.Collapsed;
        }
    }

    private async void BtnStart_Click(object sender, RoutedEventArgs e)
    {
        if (_running) return;

        // 已完成：此按钮变为"完成"
        if (_completed)
        {
            DialogResult = true; // 赋值即触发关窗，无需再显式 Close
            return;
        }

        var dir = TxtInstallDir.Text.Trim();
        if (string.IsNullOrWhiteSpace(dir))
        {
            ThemedMsg.Show(this, "请填写安装目录", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var source = (CmbSource.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "official";
        var loader = SelectedLoader;

        if (loader is "forge" or "neoforge" && string.IsNullOrWhiteSpace(SelectedLoaderVersion))
        {
            ThemedMsg.Show(this, "请先选择加载器版本（或等待版本列表加载完成）", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            Directory.CreateDirectory(dir);
        }
        catch (Exception ex)
        {
            ThemedMsg.Show(this, $"无法创建安装目录：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        _cts = new CancellationTokenSource();
        _running = true;
        BtnStart.IsEnabled = false;
        CmbLoader.IsEnabled = false;
        CmbLoaderVersion.IsEnabled = false;
        BtnCancel.Content = "停止下载";
        TxtStatus.Text = "正在获取版本信息...";
        TxtDetail.Text = "";
        PbProgress.IsIndeterminate = true;
        StartLoaderAnimation();

        var progress = new Progress<InstallerProgressChangedEventArgs>(ev =>
        {
            if (ev.TotalTasks > 0)
            {
                PbProgress.IsIndeterminate = false;
                PbProgress.Maximum = ev.TotalTasks;
                PbProgress.Value = Math.Min(ev.ProgressedTasks, ev.TotalTasks);
                TxtStatus.Text = $"正在下载：{ev.Name}";
                TxtDetail.Text = $"{ev.ProgressedTasks} / {ev.TotalTasks} 个文件";
            }
            else
            {
                PbProgress.IsIndeterminate = true;
                TxtStatus.Text = $"正在下载：{ev.Name}";
                TxtDetail.Text = "";
            }
        });

        var loaderProgress = new Progress<string>(text =>
        {
            PbProgress.IsIndeterminate = true;
            TxtStatus.Text = text;
            TxtDetail.Text = "";
        });

        try
        {
            // Forge/NeoForge 需要 Java 才能运行安装器
            if (loader is "forge" or "neoforge" && JavaLocator.Find(_javaPath) == null)
            {
                if (!await EnsureJavaAsync()) return;
            }

            var final = await _service.InstallVersionToAsync(
                _version, dir, source, _threads, loader,
                SelectedLoaderVersion, _javaPath,
                progress, loaderProgress, _cts.Token);

            InstalledVersionName = string.IsNullOrWhiteSpace(final) ? _version : final;
            _completed = true;
            PbProgress.IsIndeterminate = false;
            PbProgress.Maximum = 100;
            PbProgress.Value = 100;
            TxtDetail.Text = "";

            TxtStatus.Text = loader is "vanilla"
                ? $"{_version} 下载完成"
                : $"{loader} 安装完成：{InstalledVersionName}";

            BtnStart.Content = "完成";
            BtnStart.IsEnabled = true;
            BtnCancel.Content = "关闭";
        }
        catch (OperationCanceledException)
        {
            TxtStatus.Text = "已取消下载";
        }
        catch (Exception ex)
        {
            TxtStatus.Text = "下载失败";
            ThemedMsg.Show(this,
                $"下载失败：{ex.Message}\n\n如果网络不稳定，可把下载源切换为 BMCLAPI 镜像后重试。",
                "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _running = false;
            StopLoaderAnimation();
            PbProgress.IsIndeterminate = false;
            CmbLoader.IsEnabled = true;
            CmbLoaderVersion.IsEnabled = true;
            BtnCancel.IsEnabled = true; // 恢复"停止下载"时禁用的取消按钮
            if (!_completed)
            {
                BtnStart.Content = "重试";
                BtnStart.IsEnabled = true;
                BtnCancel.Content = "取消";
            }
            _cts?.Dispose();
            _cts = null;
        }
    }

    // ===================== 加载动画（镐子挥动） =====================

    private void StartLoaderAnimation()
    {
        AnimPanel.Visibility = Visibility.Visible;
        var swing = new DoubleAnimation(-22, 26, TimeSpan.FromMilliseconds(320))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut }
        };
        AnimPickaxeRotate.BeginAnimation(RotateTransform.AngleProperty, swing);
    }

    private void StopLoaderAnimation()
    {
        AnimPickaxeRotate.BeginAnimation(RotateTransform.AngleProperty, null);
        AnimPanel.Visibility = Visibility.Collapsed;
    }

    /// <summary>未检测到 Java 时，询问并自动下载 Java 21 到启动器目录。</summary>
    private async Task<bool> EnsureJavaAsync()
    {
        var r = ThemedMsg.Show(this,
            "安装 Forge / NeoForge 需要 Java，但没有检测到可用的 Java。\n\n" +
            "是否现在自动下载并配置 Java 21？（约 200MB）",
            "需要 Java", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r != MessageBoxResult.Yes) return false;

        _running = true;
        BtnStart.IsEnabled = false;
        PbProgress.IsIndeterminate = true;
        try
        {
            await JavaInstaller.InstallAsync((downloaded, total) => Dispatcher.Invoke(() =>
            {
                if (total > 0)
                {
                    PbProgress.IsIndeterminate = false;
                    PbProgress.Maximum = total;
                    PbProgress.Value = Math.Min(downloaded, total);
                    TxtStatus.Text = $"正在下载 Java 21：{downloaded / 1024 / 1024} MB / {total / 1024 / 1024} MB";
                }
                else
                {
                    PbProgress.IsIndeterminate = true;
                    TxtStatus.Text = "正在下载 Java 21...";
                }
            }), _cts?.Token ?? CancellationToken.None);

            _javaPath = JavaInstaller.DefaultJavaPath;
            return true;
        }
        catch (Exception ex)
        {
            ThemedMsg.Show(this, $"Java 下载失败：{ex.Message}", "错误",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        finally
        {
            _running = false;
            BtnStart.IsEnabled = true;
            BtnCancel.IsEnabled = true; // Java 下载期间点"停止下载"会禁用取消按钮，这里统一恢复
            PbProgress.IsIndeterminate = false;
        }
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        if (_running)
        {
            BtnCancel.IsEnabled = false;
            TxtStatus.Text = "正在取消...";
            _cts?.Cancel();
            return;
        }
        DialogResult = _completed; // 赋值即触发关窗，无需再显式 Close
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        if (_running && !_closingConfirmed)
        {
            var r = ThemedMsg.Show(this, "正在下载，确定要取消并关闭吗？", "确认",
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) return;
            _closingConfirmed = true; // 已确认，后续 OnClosing 不再重复询问
            _cts?.Cancel();
        }
        DialogResult = _completed; // 赋值即触发关窗；若再显式 Close 会与 OnClosing 的取消逻辑打架
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        // 已经确认过关闭（BtnClose/上一轮 OnClosing），直接放行，避免二次弹框
        if (_running && !_closingConfirmed)
        {
            var r = ThemedMsg.Show(this, "正在下载，确定要取消并关闭吗？", "确认",
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            _closingConfirmed = true;
            _cts?.Cancel();
        }
    }
}
