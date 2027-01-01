using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CmlLib.Core.Auth;
using ShiningGlowCraftLauncher.Dialogs;
using ShiningGlowCraftLauncher.Services;

namespace ShiningGlowCraftLauncher;

/// <summary>
/// 联机页（Page_Multiplayer）：本地一键开服（原版 / Fabric / Forge）、控制台与命令、
/// 加入服务器（Server List Ping + 启动直连）、收藏服务器读写（与 ServersWindow 共用 servers.json）。
/// </summary>
public partial class MainWindow
{
    // ===================== 联机页状态 =====================

    /// <summary>联机页专用 HttpClient（清单 / 服务端 jar / GitHub 发布页，5 分钟超时）。</summary>
    private static readonly HttpClient OnlineHttp = AppInfo.CreateHttpClient(TimeSpan.FromMinutes(5));

    private Process? _serverProcess;
    private string _serverDir = "";
    private int _serverConsoleLines;
    private const int ServerConsoleMaxLines = 2000;
    private bool _serverModeIsMod;
    private readonly ObservableCollection<ServerEntry> _favServers = new();
    private bool _favLoaded;

    private static string FavFilePath => Path.Combine(ConfigService.UserDataDir, "servers.json");

    // ===================== 页面刷新 =====================

    /// <summary>进入联机页时刷新：版本下拉、收藏列表与局域网地址提示。</summary>
    private void RefreshOnlinePage()
    {
        try
        {
            var previous = CmbServerVersion.SelectedItem?.ToString();
            CmbServerVersion.Items.Clear();
            foreach (var v in _launchService.GetSelectableVersions()
                         .OrderByDescending(v => v, StringComparer.OrdinalIgnoreCase))
                CmbServerVersion.Items.Add(v);

            if (!string.IsNullOrEmpty(previous) && CmbServerVersion.Items.Contains(previous))
                CmbServerVersion.SelectedItem = previous;
            else
            {
                var current = CmbLocalVersions.SelectedItem?.ToString();
                if (!string.IsNullOrEmpty(current) && CmbServerVersion.Items.Contains(current))
                    CmbServerVersion.SelectedItem = current;
                else if (CmbServerVersion.Items.Count > 0)
                    CmbServerVersion.SelectedIndex = 0;
            }

            if (!_favLoaded)
            {
                LoadFavServers();
                _favLoaded = true;
            }
            LstFavServers.ItemsSource = _favServers;

            UpdateServerModeVisual();
            UpdateLanHint();
        }
        catch (Exception ex)
        {
            ThemedMsg.Show($"刷新联机页失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>UdpClient 技巧取本机局域网 IPv4（不真正发包，失败返回空串）。</summary>
    private static string GetLanIp()
    {
        try
        {
            using var udp = new UdpClient();
            udp.Connect("8.8.8.8", 80);
            var ep = udp.Client?.LocalEndPoint as IPEndPoint;
            return ep?.Address.ToString() ?? "";
        }
        catch
        {
            return "";
        }
    }

    private void UpdateLanHint()
    {
        TxtLanHint.Text = "局域网地址检测中…";
        var port = int.TryParse(TxtServerPort.Text.Trim(), out var p) && p is > 0 and < 65536 ? p : 25565;
        Task.Run(() =>
        {
            var ip = GetLanIp();
            try
            {
                Dispatcher.BeginInvoke(() =>
                    TxtLanHint.Text = string.IsNullOrEmpty(ip)
                        ? "未能检测到局域网 IP，请手动查看本机 IPv4 地址。"
                        : $"局域网朋友可输入：{ip}:{port}");
            }
            catch { /* 窗口正在关闭 */ }
        });
    }

    /// <summary>解析 ip 或 ip:port（与 ServersWindow 相同规则）。</summary>
    private static (string host, int port) ParseServerAddress(string raw, int defaultPort = 25565)
    {
        var address = (raw ?? "").Trim();
        var host = address;
        var port = defaultPort;
        var colon = address.LastIndexOf(':');
        if (colon > 0 && int.TryParse(address[(colon + 1)..], out var p) && p is > 0 and < 65536)
        {
            host = address[..colon];
            port = p;
        }
        return (host, port);
    }

    /// <summary>把服务器名称安全化为文件夹名：空白与非法字符替换为下划线。</summary>
    private static string SafeServerName(string raw)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder();
        foreach (var ch in (raw ?? "").Trim())
            sb.Append(char.IsWhiteSpace(ch) || invalid.Contains(ch) ? '_' : ch);
        var name = sb.ToString().Trim('.', '_');
        return string.IsNullOrEmpty(name) ? "server" : name;
    }

    // ===================== 卡片A：一键开服 =====================

    private void ServerMode_Click(object sender, RoutedEventArgs e)
    {
        _serverModeIsMod = (sender as Button)?.Tag?.ToString() == "mod";
        UpdateServerModeVisual();
    }

    /// <summary>模式按钮组选中态 + ViaVersion 开关可用性（仿主题模式按钮的写法）。</summary>
    private void UpdateServerModeVisual()
    {
        if (BtnModeVanilla is null) return;
        foreach (var (btn, isMod) in new[] { (BtnModeVanilla, false), (BtnModeMod, true) })
        {
            if (isMod == _serverModeIsMod)
            {
                btn.SetResourceReference(Control.BackgroundProperty, "ThemeColor");
                btn.Foreground = Brushes.White;
                btn.SetResourceReference(Control.BorderBrushProperty, "AccentText");
                btn.FontWeight = FontWeights.Bold;
            }
            else
            {
                btn.Background = Brushes.Transparent;
                btn.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
                btn.SetResourceReference(Control.BorderBrushProperty, "ControlBorderColor");
                btn.FontWeight = FontWeights.Normal;
            }
        }

        ChkViaVersion.IsEnabled = _serverModeIsMod;
        if (!_serverModeIsMod) ChkViaVersion.IsChecked = false;
        TxtViaHint.Text = _serverModeIsMod
            ? "Fabric / Quilt 模组服可自动下载服务端并带上 mods；Forge 服需要该版本已安装 Forge 安装器。"
            : "纯净服不支持 ViaVersion，请切换到「整合包 / 模组服」后勾选。";
    }

    private async void BtnCreateServer_Click(object sender, RoutedEventArgs e)
    {
        if (_serverProcess is { HasExited: false })
        {
            ThemedMsg.Show("已有服务器正在运行，请先停止再创建新服务器。", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var version = CmbServerVersion.SelectedItem?.ToString();
        if (string.IsNullOrEmpty(version))
        {
            ThemedMsg.Show("没有可开服的游戏版本，请先到「下载」页安装一个版本。", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!int.TryParse(TxtServerPort.Text.Trim(), out var port) || port is < 1024 or > 65535)
        {
            ThemedMsg.Show("端口需为 1024 - 65535 之间的整数（默认 25565）。", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dir = Path.Combine(_config.GamePath, "servers", SafeServerName(TxtServerName.Text));
        try
        {
            BtnCreateServer.IsEnabled = false;
            SetBusy(true);
            SetStatus($"正在准备服务器目录：{dir}");
            Directory.CreateDirectory(dir);
            _serverDir = dir;

            string jarPath;
            var loader = _serverModeIsMod ? _launchService.DetectLoader(version) : "";
            if (!_serverModeIsMod)
            {
                SetStatus($"正在下载 {version} 原版服务端 server.jar…");
                jarPath = await EnsureVanillaServerJarAsync(version, dir);
            }
            else if (loader is "fabric" or "quilt")
            {
                SetStatus($"正在下载 {version} Fabric 服务端…");
                jarPath = await EnsureFabricServerJarAsync(version, dir);
                CopyInstanceMods(version, dir);
            }
            else if (loader is "forge" or "neoforge")
            {
                SetStatus($"正在准备 {version} Forge 服务端…");
                jarPath = await PrepareForgeServerAsync(version, dir);
                CopyInstanceMods(version, dir);
            }
            else
            {
                SetStatus("该版本未检测到加载器，按原版服务端开服（mods 仍会复制）。");
                jarPath = await EnsureVanillaServerJarAsync(version, dir);
                CopyInstanceMods(version, dir);
            }

            if (ChkViaVersion.IsChecked == true)
                await TryInstallViaVersionAsync(dir);

            File.WriteAllText(Path.Combine(dir, "eula.txt"), "eula=true\n");
            SetStatus("正在启动服务器进程…");
            StartServerProcess(jarPath, dir, port);
        }
        catch (Exception ex)
        {
            ThemedMsg.Show($"创建服务器失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            SetStatus("创建服务器失败");
        }
        finally
        {
            // 服务器成功启动则保持禁用，失败时恢复可点
            BtnCreateServer.IsEnabled = _serverProcess is not { HasExited: false };
            SetBusy(false);
        }
    }

    /// <summary>按 Mojang 版本清单下载原版 server.jar（已存在则复用）。</summary>
    private async Task<string> EnsureVanillaServerJarAsync(string version, string dir)
    {
        var jar = Path.Combine(dir, "server.jar");
        if (File.Exists(jar) && new FileInfo(jar).Length > 1024 * 1024) return jar;

        var manifestJson = await OnlineHttp.GetStringAsync("https://piston-meta.mojang.com/mc/game/version_manifest_v2.json");
        string? versionUrl = null;
        using (var manifest = JsonDocument.Parse(manifestJson))
        {
            foreach (var v in manifest.RootElement.GetProperty("versions").EnumerateArray())
            {
                if (v.GetProperty("id").GetString() == version)
                {
                    versionUrl = v.GetProperty("url").GetString();
                    break;
                }
            }
        }
        if (string.IsNullOrEmpty(versionUrl))
            throw new InvalidOperationException($"Mojang 版本清单中没有找到 {version}，请确认版本已发布。");

        var versionJson = await OnlineHttp.GetStringAsync(versionUrl);
        string serverUrl;
        using (var vdoc = JsonDocument.Parse(versionJson))
        {
            var serverUrlRaw = vdoc.RootElement.TryGetProperty("downloads", out var downloads)
                               && downloads.TryGetProperty("server", out var server)
                               && server.TryGetProperty("url", out var uEl)
                ? uEl.GetString()
                : null;
            if (string.IsNullOrEmpty(serverUrlRaw))
                throw new InvalidOperationException($"{version} 没有官方 server.jar（快照等版本不支持原版开服）。");
            serverUrl = serverUrlRaw;
        }

        await DownloadToFileAsync(serverUrl, jar);
        return jar;
    }

    /// <summary>下载 Fabric / Quilt 官方服务端一体化 jar（installer 1.0.1，失败回退 1.0.0）。</summary>
    private async Task<string> EnsureFabricServerJarAsync(string version, string dir)
    {
        var jar = Path.Combine(dir, "fabric-server.jar");
        if (File.Exists(jar) && new FileInfo(jar).Length > 1024 * 1024) return jar;

        var loaderJson = await OnlineHttp.GetStringAsync("https://meta.fabricmc.net/v2/versions/loader");
        string? loader = null;
        using (var doc = JsonDocument.Parse(loaderJson))
        {
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.TryGetProperty("version", out var ve) && ve.ValueKind == JsonValueKind.String)
                {
                    loader = ve.GetString();
                    break;
                }
            }
        }
        if (string.IsNullOrEmpty(loader))
            throw new InvalidOperationException("未能从 Fabric 元数据获取 loader 版本。");

        foreach (var installer in new[] { "1.0.1", "1.0.0" })
        {
            var url = $"https://meta.fabricmc.net/v2/versions/loader/{Uri.EscapeDataString(version)}/{Uri.EscapeDataString(loader)}/{installer}/server/jar";
            try
            {
                await DownloadToFileAsync(url, jar);
                return jar;
            }
            catch (HttpRequestException) when (installer != "1.0.0")
            {
                // installer 1.0.1 不可用时回退 1.0.0 再试一次
            }
        }
        throw new InvalidOperationException("Fabric 服务端下载失败，请检查网络或改用纯净服模式。");
    }

    /// <summary>把所选实例 versions/&lt;版本&gt;/mods 复制到服务器 mods（单个文件失败不阻断）。</summary>
    private void CopyInstanceMods(string version, string serverDir)
    {
        var real = _launchService.DisplayToRealVersion.TryGetValue(version, out var mapped)
                   && !string.IsNullOrEmpty(mapped)
            ? mapped
            : version;
        var src = Path.Combine(_config.GamePath, "versions", real, "mods");
        if (!Directory.Exists(src)) return;

        var dst = Path.Combine(serverDir, "mods");
        Directory.CreateDirectory(dst);
        foreach (var file in Directory.GetFiles(src))
        {
            try { File.Copy(file, Path.Combine(dst, Path.GetFileName(file)), overwrite: true); }
            catch { /* 文件被占用等个别失败不阻断开服 */ }
        }
    }

    /// <summary>Forge / NeoForge：找到安装器 jar 后执行 --installServer；找不到则如实提示先安装该版本。</summary>
    private async Task<string> PrepareForgeServerAsync(string version, string dir)
    {
        var real = _launchService.DisplayToRealVersion.TryGetValue(version, out var mapped)
                   && !string.IsNullOrEmpty(mapped)
            ? mapped
            : version;
        var versionDir = Path.Combine(_config.GamePath, "versions", real);

        var installer = FindForgeInstallerJar(versionDir);
        if (installer == null)
            throw new InvalidOperationException(
                $"未找到 {version} 的 Forge / NeoForge 安装器 jar。\n" +
                "请先在「下载」页安装该 Forge 版本（安装器会随版本一起下载），再回来开服。");

        var java = JavaLocator.Find(_config.JavaPath)
            ?? throw new InvalidOperationException("未找到可用的 Java，无法运行 Forge 安装器。");

        var psi = new ProcessStartInfo(java, $"-Xmx1G -jar \"{installer}\" --installServer")
        {
            WorkingDirectory = dir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using (var proc = Process.Start(psi)
                   ?? throw new InvalidOperationException("Forge 安装器启动失败。"))
        {
            _ = proc.StandardOutput.ReadToEndAsync();
            _ = proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();
            if (!proc.HasExited) proc.Kill(entireProcessTree: true);
        }

        // 安装产物优先级：run.jar（1.17+）→ *-server.jar → *-universal.jar → 目录里最新的 jar
        var jars = Directory.GetFiles(dir, "*.jar")
            .Where(f => !string.Equals(f, installer, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var serverJar = jars.FirstOrDefault(f => Path.GetFileName(f).Equals("run.jar", StringComparison.OrdinalIgnoreCase))
            ?? jars.FirstOrDefault(f => Path.GetFileName(f).Contains("-server", StringComparison.OrdinalIgnoreCase))
            ?? jars.FirstOrDefault(f => Path.GetFileName(f).Contains("universal", StringComparison.OrdinalIgnoreCase))
            ?? jars.OrderByDescending(File.GetLastWriteTime).FirstOrDefault();
        if (serverJar == null)
            throw new InvalidOperationException("Forge 安装器执行完毕，但没有生成服务端 jar，请打开服务器文件夹检查安装结果。");
        return serverJar;
    }

    /// <summary>在版本目录与 libraries 的 forge / neoforge 子树里搜索安装器 jar。</summary>
    private string? FindForgeInstallerJar(string versionDir)
    {
        try
        {
            if (Directory.Exists(versionDir))
            {
                var hit = Directory.GetFiles(versionDir, "*.jar")
                    .FirstOrDefault(f => Path.GetFileName(f).Contains("installer", StringComparison.OrdinalIgnoreCase));
                if (hit != null) return hit;
            }
            foreach (var sub in new[]
                     {
                         Path.Combine(_config.GamePath, "libraries", "net", "minecraftforge"),
                         Path.Combine(_config.GamePath, "libraries", "net", "neoforged")
                     })
            {
                if (!Directory.Exists(sub)) continue;
                var hit = Directory.GetFiles(sub, "*-installer.jar", SearchOption.AllDirectories).FirstOrDefault();
                if (hit != null) return hit;
            }
        }
        catch { /* 目录不可读时按未找到处理 */ }
        return null;
    }

    /// <summary>下载 ViaVersion 最新版 jar 到服务器 mods（失败仅提示，不阻断开服）。</summary>
    private async Task TryInstallViaVersionAsync(string dir)
    {
        try
        {
            var modsDir = Path.Combine(dir, "mods");
            Directory.CreateDirectory(modsDir);
            var json = await OnlineHttp.GetStringAsync("https://api.github.com/repos/ViaVersion/ViaVersion/releases/latest");
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            {
                SetStatus("ViaVersion 发布页没有资产信息，已跳过跨版本兼容。");
                return;
            }
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                if (!name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(url)) continue;
                await DownloadToFileAsync(url, Path.Combine(modsDir, name));
                SetStatus($"已安装 ViaVersion：{name}");
                return;
            }
            SetStatus("ViaVersion 最新版没有可用的 jar 资产，已跳过。");
        }
        catch (Exception ex)
        {
            SetStatus($"ViaVersion 下载失败（不影响开服）：{ex.Message}");
        }
    }

    /// <summary>下载到临时文件再原子移动，避免半截 jar 被当成有效文件复用。</summary>
    private static async Task DownloadToFileAsync(string url, string target)
    {
        var bytes = await OnlineHttp.GetByteArrayAsync(url);
        var tmp = target + ".tmp";
        await File.WriteAllBytesAsync(tmp, bytes);
        File.Move(tmp, target, overwrite: true);
    }

    /// <summary>启动服务器进程并把控制台输出接到页面 TextBox（最多保留 2000 行）。</summary>
    private void StartServerProcess(string jarPath, string dir, int port)
    {
        var java = JavaLocator.Find(_config.JavaPath)
            ?? throw new InvalidOperationException("未找到可用的 Java，请在「设置」中配置 Java 路径或先安装 Java。");

        var serverRamMb = Math.Max(1024, _config.GlobalRamMb / 2);
        var jarName = Path.GetFileName(jarPath);

        // Forge 1.17+ 的服务端产物（run.jar / universal.jar）不能直接 java -jar 启动，
        // 必须走安装器生成的 run.bat（内部带 launchwrapper 参数）
        var runBat = Path.Combine(dir, "run.bat");
        var needsRunBat = File.Exists(runBat) &&
                          (jarName.Equals("run.jar", StringComparison.OrdinalIgnoreCase)
                           || jarName.Contains("universal", StringComparison.OrdinalIgnoreCase)
                           || jarName.Contains("forge", StringComparison.OrdinalIgnoreCase));

        string exe, args;
        if (needsRunBat)
        {
            exe = "cmd.exe";
            args = "/c run.bat nogui";
        }
        else
        {
            exe = java;
            args = $"-Xmx{serverRamMb}M -jar \"{jarName}\" nogui";
        }

        var psi = new ProcessStartInfo(exe, args)
        {
            WorkingDirectory = dir,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        var process = Process.Start(psi) ?? throw new InvalidOperationException("服务器进程启动失败。");
        _serverProcess = process;
        _serverConsoleLines = 0;
        TxtServerConsole.Text = "";
        process.OutputDataReceived += (_, args) => AppendServerConsoleLine(args.Data);
        process.ErrorDataReceived += (_, args) => AppendServerConsoleLine(args.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.Exited += (_, _) =>
        {
            try
            {
                Dispatcher.BeginInvoke(() =>
                {
                    TxtServerBadge.Text = "已停止";
                    PanelServerRunning.Visibility = Visibility.Collapsed;
                    BtnCreateServer.IsEnabled = true;
                    SetStatus($"服务器进程已退出（{Path.GetFileName(dir)}）");
                    if (ReferenceEquals(_serverProcess, process)) _serverProcess = null;
                    try { process.Dispose(); } catch { }
                });
            }
            catch { /* 窗口正在关闭 */ }
        };

        PanelServerRunning.Visibility = Visibility.Visible;
        TxtServerBadge.Text = $"运行中 · 端口 {port}";
        BtnCreateServer.IsEnabled = false;
        SetStatus($"服务器已启动：{Path.GetFileName(dir)}（端口 {port}，内存 {serverRamMb}M）");
        UpdateLanHint();
    }

    private void AppendServerConsoleLine(string? line)
    {
        if (line == null) return;
        try
        {
            Dispatcher.BeginInvoke(() =>
            {
                TxtServerConsole.AppendText(line + Environment.NewLine);
                _serverConsoleLines++;
                if (_serverConsoleLines > ServerConsoleMaxLines)
                {
                    // 截掉最旧的一半行，保留最近的输出
                    var text = TxtServerConsole.Text;
                    var cut = 0;
                    var seen = 0;
                    for (var i = 0; i < text.Length; i++)
                    {
                        if (text[i] != '\n') continue;
                        seen++;
                        cut = i + 1;
                        if (seen >= ServerConsoleMaxLines / 2) break;
                    }
                    TxtServerConsole.Text = text[cut..];
                    _serverConsoleLines = ServerConsoleMaxLines / 2;
                }
                TxtServerConsole.ScrollToEnd();
            });
        }
        catch { /* 窗口正在关闭，Dispatcher 已停机 */ }
    }

    private void SendServerCommand()
    {
        var cmd = TxtServerCommand.Text.Trim();
        if (cmd.Length == 0) return;
        if (_serverProcess is not { HasExited: false })
        {
            SetStatus("服务器未在运行，命令未发送");
            return;
        }
        try
        {
            _serverProcess.StandardInput.WriteLine(cmd);
            _serverProcess.StandardInput.Flush();
            TxtServerCommand.Clear();
        }
        catch (Exception ex)
        {
            ThemedMsg.Show($"发送命令失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnSendServerCmd_Click(object sender, RoutedEventArgs e) => SendServerCommand();

    private void TxtServerCommand_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        SendServerCommand();
        e.Handled = true;
    }

    private async void BtnStopServer_Click(object sender, RoutedEventArgs e)
    {
        var process = _serverProcess;
        if (process is not { HasExited: false })
        {
            SetStatus("服务器未在运行");
            return;
        }
        BtnStopServer.IsEnabled = false;
        try
        {
            process.StandardInput.WriteLine("stop");
            process.StandardInput.Flush();
            SetStatus("正在停止服务器（已发送 stop）…");
            await Task.Run(() =>
            {
                try { return process.WaitForExit(15000); } catch { return false; }
            });
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                SetStatus("服务器未及时退出，已强制结束进程。");
            }
        }
        catch (Exception ex)
        {
            ThemedMsg.Show($"停止服务器失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            BtnStopServer.IsEnabled = true;
        }
    }

    private void BtnOpenServerFolder_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_serverDir) || !Directory.Exists(_serverDir))
        {
            ThemedMsg.Show("服务器文件夹还不存在，请先创建并启动服务器。", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        OpenFolder(_serverDir);
    }

    /// <summary>窗口关闭时清理本地服务器：先发 stop 优雅退出，超时再强杀兜底。</summary>
    private void TryCloseServerOnExit()
    {
        var process = _serverProcess;
        if (process == null) return;
        try
        {
            if (!process.HasExited)
            {
                try
                {
                    process.StandardInput.WriteLine("stop");
                    process.StandardInput.Flush();
                    process.WaitForExit(3000);
                }
                catch { /* 管道已断开则直接走强杀 */ }
                if (!process.HasExited)
                {
                    try { process.Kill(entireProcessTree: true); } catch { }
                }
            }
        }
        catch { }
        finally
        {
            try { process.Dispose(); } catch { }
            _serverProcess = null;
        }
    }

    // ===================== 卡片B：加入服务器 =====================

    private async void BtnPingServer_Click(object sender, RoutedEventArgs e)
    {
        var raw = TxtJoinAddress.Text.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            ThemedMsg.Show("请先填写服务器地址（ip 或 ip:port）。", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var (host, port) = ParseServerAddress(raw);
        BtnPingServer.IsEnabled = false;
        TxtPingResult.Text = "正在检测…";
        try
        {
            var status = await ServerPing.PingAsync(host, port);
            TxtPingResult.Text = status.Online_
                ? $"在线 · {status.Online}/{status.Max} 人 · 延迟 {status.LatencyMs} ms · 版本 {status.VersionName}\n" +
                  $"MOTD：{(string.IsNullOrWhiteSpace(status.Motd) ? "（无）" : status.Motd)}"
                : $"离线或无法连接：{status.Motd}";
        }
        catch (Exception ex)
        {
            TxtPingResult.Text = "检测失败：" + ex.Message;
        }
        finally
        {
            BtnPingServer.IsEnabled = true;
        }
    }

    private async void BtnJoinServer_Click(object sender, RoutedEventArgs e)
    {
        var raw = TxtJoinAddress.Text.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            ThemedMsg.Show("请先填写要加入的服务器地址（ip 或 ip:port）。", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        await JoinServerAsync(raw);
    }

    /// <summary>用主页当前版本启动游戏并直连服务器（与主页 BtnLaunch_Click 相同的流程，额外设置 ServerIp / ServerPort）。</summary>
    private async Task JoinServerAsync(string address, string? displayName = null)
    {
        if (_gameProcess is { HasExited: false })
        {
            ThemedMsg.Show("游戏正在运行，请先退出游戏再直连服务器。", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var version = CmbLocalVersions.SelectedItem?.ToString() ?? CmbServerVersion.SelectedItem?.ToString();
        if (string.IsNullOrEmpty(version))
        {
            ThemedMsg.Show("没有可启动的游戏版本，请先到「下载」页安装一个版本。", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (CurrentAccount() is null)
        {
            ShowPage(Page_Accounts);
            ThemedMsg.Show("请先在「账号管理」中添加一个游戏账号，再加入服务器。", "还没有账号",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var (host, port) = ParseServerAddress(address);
        TxtJoinAddress.Text = $"{host}:{port}";

        var isolated = IsVersionIsolated(version);
        var vCfg = ConfigService.LoadVersion(_config.GamePath, version);
        var ram = isolated ? (vCfg.RamMb > 0 ? vCfg.RamMb : _config.GlobalRamMb) : _config.GlobalRamMb;
        var java = isolated && !string.IsNullOrWhiteSpace(vCfg.JavaPath) ? vCfg.JavaPath : _config.JavaPath;

        try
        {
            BtnJoinServer.IsEnabled = false;
            var ready = _launchService.IsVersionReady(version);
            SetStatus($"正在启动 {version} 并直连 {host}:{port}…");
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
            option.ServerIp = host;
            option.ServerPort = port;
            // 记入「最近服务器」（快速启动面板数据源）；内部已 try-catch，失败不影响启动
            RecentServers.Record(displayName ?? host, host, port);

            var process = await _launchService.LaunchAsync(version, option, installIfNeeded: !ready);
            if (process == null)
            {
                SetStatus("启动失败：未能创建游戏进程");
                return;
            }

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
                var lived = DateTime.Now - startedAt;
                PlaytimeService.RecordEnd(version, lived);
                RefreshDashboard();
                SetStatus($"游戏已退出（{version}）");
                // 与主页一致：句柄仍指向本进程才清空
                if (ReferenceEquals(_gameProcess, process)) _gameProcess = null;
                process.Dispose();
                FriendsNotifyGameExit();
            });

            await Task.Delay(1500);
            if (!process.HasExited)
                SetStatus($"游戏已启动，正在尝试直连 {host}:{port}（{version}）");
        }
        catch (Exception ex)
        {
            ThemedMsg.Show($"启动失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            SetStatus("启动失败");
        }
        finally
        {
            BtnJoinServer.IsEnabled = true;
            SetBusy(false);
        }
    }

    // ===================== 收藏的服务器（servers.json 与 ServersWindow 共用） =====================

    private void LoadFavServers()
    {
        _favServers.Clear();
        try
        {
            if (!File.Exists(FavFilePath)) return;
            var list = JsonSerializer.Deserialize<List<ServerEntry>>(File.ReadAllText(FavFilePath));
            if (list == null) return;
            foreach (var s in list) _favServers.Add(s);
        }
        catch { }
    }

    private void SaveFavServers()
    {
        try
        {
            Directory.CreateDirectory(ConfigService.UserDataDir);
            File.WriteAllText(FavFilePath, JsonSerializer.Serialize(_favServers.ToList(),
                new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            ThemedMsg.Show($"保存收藏失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnAddFav_Click(object sender, RoutedEventArgs e)
    {
        PanelFavAdd.Visibility = Visibility.Visible;
        TxtFavName.Focus();
    }

    private void BtnFavCancel_Click(object sender, RoutedEventArgs e)
    {
        PanelFavAdd.Visibility = Visibility.Collapsed;
        TxtFavName.Clear();
        TxtFavAddress.Clear();
    }

    private void BtnFavConfirm_Click(object sender, RoutedEventArgs e)
    {
        var (host, port) = ParseServerAddress(TxtFavAddress.Text);
        if (string.IsNullOrWhiteSpace(host))
        {
            ThemedMsg.Show("请填写服务器地址（ip 或 ip:port）。", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var entry = new ServerEntry
        {
            Name = string.IsNullOrWhiteSpace(TxtFavName.Text) ? host : TxtFavName.Text.Trim(),
            Host = host,
            Port = port
        };
        _favServers.Add(entry);
        SaveFavServers();
        PanelFavAdd.Visibility = Visibility.Collapsed;
        TxtFavName.Clear();
        TxtFavAddress.Clear();
        SetStatus($"已收藏服务器：{entry.Name}");
    }

    private async void BtnFavPing_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not ServerEntry entry) return;
        entry.StatusText = "检测中…";
        var status = await ServerPing.PingAsync(entry.Host, entry.Port);
        if (!status.Online_)
        {
            entry.StatusText = "离线";
            entry.PlayersText = "—";
            entry.LatencyText = "—";
            entry.VersionText = "—";
            return;
        }
        entry.StatusText = string.IsNullOrWhiteSpace(status.Motd)
            ? "在线"
            : (status.Motd.Length <= 24 ? status.Motd : status.Motd[..24] + "…");
        entry.PlayersText = $"{status.Online}/{status.Max}";
        entry.LatencyText = status.LatencyMs + " ms";
        entry.VersionText = status.VersionName;
    }

    private async void BtnFavConnect_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not ServerEntry entry) return;
        await JoinServerAsync(entry.Address, entry.Name);
    }

    private void BtnFavRemove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not ServerEntry entry) return;
        _favServers.Remove(entry);
        SaveFavServers();
        SetStatus($"已删除收藏：{entry.Name}");
    }
}
