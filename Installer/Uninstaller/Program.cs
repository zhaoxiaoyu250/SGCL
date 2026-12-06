using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace SgclUninstaller;

internal static class Program
{
    private const string AppIdKey = "{B2E7C4A1-6F3D-4C8A-9E21-7A5D3B1C8F40}_is1";
    private const string AppProcessName = "ShiningGlowCraftLauncher";

    [STAThread]
    private static void Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        bool silent = args.Any(a =>
            a.Equals("/S", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("/SILENT", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("/VERYSILENT", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--silent", StringComparison.OrdinalIgnoreCase));

        string? dirArg = args
            .FirstOrDefault(a => a.StartsWith("--dir=", StringComparison.OrdinalIgnoreCase))?
            .Substring("--dir=".Length).Trim('"', ' ');

        string self = Environment.ProcessPath ?? Application.ExecutablePath;
        string selfDir = Path.GetDirectoryName(self) ?? string.Empty;
        string installDir = (string.IsNullOrWhiteSpace(dirArg) ? selfDir : dirArg).TrimEnd('\\');

        if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir))
        {
            if (!silent)
                MessageBox.Show("找不到 SGCL 的安装目录，可能已经被卸载。", "卸载 SGCL",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        // 从安装目录直接启动时，先把自身复制到临时目录再运行，否则无法删除自己所在的文件夹
        if (PathsEqual(selfDir, installDir))
        {
            try
            {
                string tempDir = Path.Combine(Path.GetTempPath(), "SGCL-Uninstall-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);
                string tempExe = Path.Combine(tempDir, Path.GetFileName(self));
                File.Copy(self, tempExe, true);
                var psi = new ProcessStartInfo(tempExe)
                {
                    UseShellExecute = false,
                    Arguments = "--dir=\"" + installDir + "\"" + (silent ? " --silent" : string.Empty)
                };
                Process.Start(psi);
                return;
            }
            catch (Exception ex)
            {
                if (!silent)
                    MessageBox.Show("无法启动卸载程序：" + ex.Message, "卸载 SGCL",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
        }

        var (gamePath, modsPath) = ReadPaths(installDir);
        bool deleteGameData = false;

        if (!silent)
        {
            using var confirm = new ConfirmForm(installDir, gamePath);
            if (confirm.ShowDialog() != DialogResult.OK) return;
            deleteGameData = confirm.DeleteGameData;
        }

        bool ok;
        if (silent)
        {
            Cleanup(installDir, deleteGameData, gamePath, modsPath, null);
            ok = !Directory.Exists(installDir);
        }
        else
        {
            using var progress = new ProgressForm(p => Cleanup(installDir, deleteGameData, gamePath, modsPath, p));
            progress.ShowDialog();
            ok = !Directory.Exists(installDir);

            if (progress.Error == null && ok)
            {
                MessageBox.Show("SGCL 已卸载。\n\n程序文件、快捷方式、配置与系统卸载入口均已清理。\n没有被删除的游戏文件会原样保留。",
                    "卸载完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else if (progress.Error == null)
            {
                MessageBox.Show("部分文件被占用，已登记为重启后自动删除。\n重启电脑后即可彻底清理干净。",
                    "卸载完成（需重启）", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else
            {
                MessageBox.Show("卸载过程中出现问题：" + progress.Error.Message, "卸载 SGCL",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        SelfDelete();
    }

    // ===================== 核心清理 =====================

    private static void Cleanup(string installDir, bool deleteGameData, string? gamePath, string? modsPath,
        IProgress<(int Percent, string Text)>? progress)
    {
        progress?.Report((3, "正在结束运行中的 SGCL…"));
        KillRunning(installDir);

        progress?.Report((15, "正在删除开始菜单与桌面快捷方式…"));
        DeleteShortcuts();

        progress?.Report((27, "正在删除系统“应用和功能”中的卸载入口…"));
        DeleteUninstallEntries(installDir);

        progress?.Report((42, "正在删除程序文件…"));
        DeleteDirectory(installDir);

        if (deleteGameData)
        {
            progress?.Report((70, "正在删除游戏数据…"));
            if (IsSafeToDelete(gamePath))
                DeleteDirectory(gamePath!);

            if (IsSafeToDelete(modsPath) &&
                !(gamePath ?? string.Empty).StartsWith(modsPath!, StringComparison.OrdinalIgnoreCase) &&
                !modsPath!.TrimEnd('\\').StartsWith((gamePath ?? "\u0000").TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                DeleteDirectory(modsPath!);
            }
        }
        else
        {
            progress?.Report((70, "已保留游戏文件（存档、模组等）"));
        }

        progress?.Report((100, "卸载完成"));
    }

    private static void KillRunning(string installDir)
    {
        foreach (var p in Process.GetProcessesByName(AppProcessName))
        {
            try
            {
                p.Kill(true);
                p.WaitForExit(5000);
            }
            catch
            {
                // 进程可能已退出或无权限，忽略
            }
        }

        // 兜底：任何从安装目录启动的进程
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                string? path = p.MainModule?.FileName;
                if (path != null && path.StartsWith(installDir + "\\", StringComparison.OrdinalIgnoreCase))
                {
                    p.Kill(true);
                    p.WaitForExit(3000);
                }
            }
            catch
            {
                // 系统进程无权限读取模块信息，忽略
            }
        }

        Thread.Sleep(300);
    }

    private static void DeleteShortcuts()
    {
        string[] startMenus =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu)
        };
        foreach (var startMenu in startMenus)
        {
            if (string.IsNullOrEmpty(startMenu)) continue;

            string group = Path.Combine(startMenu, "Programs", "SGCL");
            try
            {
                if (Directory.Exists(group)) Directory.Delete(group, true);
            }
            catch { }

            string lnk = Path.Combine(startMenu, "Programs", "SGCL.lnk");
            try
            {
                if (File.Exists(lnk)) File.Delete(lnk);
            }
            catch { }
        }

        string[] desktops =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
        };
        foreach (var desktop in desktops)
        {
            if (string.IsNullOrEmpty(desktop)) continue;
            string lnk = Path.Combine(desktop, "SGCL.lnk");
            try
            {
                if (File.Exists(lnk)) File.Delete(lnk);
            }
            catch { }
        }
    }

    private static void DeleteUninstallEntries(string installDir)
    {
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var uninstall = baseKey.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", writable: true);
                if (uninstall == null) continue;

                foreach (var name in uninstall.GetSubKeyNames())
                {
                    try
                    {
                        using var sub = uninstall.OpenSubKey(name);
                        if (sub == null) continue;

                        string display = sub.GetValue("DisplayName") as string ?? string.Empty;
                        string location = sub.GetValue("InstallLocation") as string ?? string.Empty;
                        string uninstallString = sub.GetValue("UninstallString") as string ?? string.Empty;

                        bool match =
                            name.Equals(AppIdKey, StringComparison.OrdinalIgnoreCase) ||
                            display.StartsWith("SGCL", StringComparison.OrdinalIgnoreCase) ||
                            (!string.IsNullOrEmpty(location) && PathsEqual(location, installDir)) ||
                            uninstallString.Contains(installDir, StringComparison.OrdinalIgnoreCase);

                        if (match) uninstall.DeleteSubKeyTree(name, false);
                    }
                    catch { }
                }

                // 应用路径注册项（如存在）
                try
                {
                    using var appPaths = baseKey.OpenSubKey(
                        @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths", writable: true);
                    appPaths?.DeleteSubKeyTree(AppProcessName + ".exe", false);
                }
                catch { }
            }
            catch { }
        }
    }

    private static void DeleteDirectory(string path)
    {
        if (!Directory.Exists(path)) return;

        // 前 8 次直接递归删除，逐步加长等待，处理刚退出的进程释放句柄
        for (int attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                ClearReadOnly(path);
                Directory.Delete(path, true);
                return;
            }
            catch
            {
                Thread.Sleep(200 * (attempt + 1));
            }
        }

        // 兜底：逐文件删除，仍失败的登记重启后删除
        try
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).ToList())
            {
                try
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                    File.Delete(file);
                }
                catch
                {
                    ScheduleDeleteOnReboot(file);
                }
            }

            foreach (var dir in Directory.EnumerateDirectories(path, "*", SearchOption.AllDirectories)
                         .OrderByDescending(d => d.Length).ToList())
            {
                try { Directory.Delete(dir, false); } catch { }
            }

            Directory.Delete(path, false);
        }
        catch
        {
            ScheduleDeleteOnReboot(path);
        }
    }

    private static void ClearReadOnly(string path)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                try
                {
                    var attr = File.GetAttributes(file);
                    if ((attr & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(file, attr & ~FileAttributes.ReadOnly);
                }
                catch { }
            }
        }
        catch { }
    }

    // ===================== 读取配置与安全判断 =====================

    private static (string? GamePath, string? ModsPath) ReadPaths(string installDir)
    {
        try
        {
            string cfg = Path.Combine(installDir, "sgcl_config.json");
            if (!File.Exists(cfg)) return (null, null);

            using var doc = JsonDocument.Parse(File.ReadAllText(cfg));
            string? game = doc.RootElement.TryGetProperty("GamePath", out var g) ? g.GetString() : null;
            string? mods = doc.RootElement.TryGetProperty("ModsPath", out var m) ? m.GetString() : null;

            return (
                string.IsNullOrWhiteSpace(game) ? null : game,
                string.IsNullOrWhiteSpace(mods) ? null : mods);
        }
        catch
        {
            return (null, null);
        }
    }

    /// <summary>只允许删除明确的 Minecraft 数据目录，防止误删用户其他文件。</summary>
    private static bool IsSafeToDelete(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;

        try
        {
            string full = Path.GetFullPath(path).TrimEnd('\\');
            if (full.Length < 12) return false;

            string root = (Path.GetPathRoot(full) ?? string.Empty).TrimEnd('\\');
            if (full.Equals(root, StringComparison.OrdinalIgnoreCase)) return false;

            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\');
            if (windows.Length > 0 && full.StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase))
                return false;

            string leaf = Path.GetFileName(full);
            return leaf.Equals(".minecraft", StringComparison.OrdinalIgnoreCase)
                   || leaf.Equals("SGCL", StringComparison.OrdinalIgnoreCase)
                   || full.Contains("minecraft", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    // ===================== 工具 =====================

    private static bool PathsEqual(string a, string b)
    {
        try
        {
            return Path.GetFullPath(a).TrimEnd('\\')
                .Equals(Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static void SelfDelete()
    {
        try
        {
            string? self = Environment.ProcessPath;
            if (self == null) return;

            string dir = Path.GetDirectoryName(self) ?? string.Empty;
            // 等待自身进程完全退出后再删除；失败重试一次
            // 注意：if 必须整体加括号，否则 cmd 会把后续 & 链一起吞掉
            string args = "/c ping -n 5 127.0.0.1 >nul & del /f /q \"" + self +
                          "\" & (if exist \"" + self + "\" ping -n 3 127.0.0.1 >nul & del /f /q \"" + self + "\")";
            // 只清理卸载程序自己的临时目录，避免误删其他位置
            if (dir.IndexOf("SGCL-Uninstall-", StringComparison.OrdinalIgnoreCase) >= 0)
                args += " & ping -n 2 127.0.0.1 >nul & rd /s /q \"" + dir + "\"";

            Process.Start(new ProcessStartInfo("cmd.exe", args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                // 不能把待删除目录当作工作目录，否则 rd 会失败
                WorkingDirectory = Environment.SystemDirectory
            });
        }
        catch { }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string existingFile, string? newFile, int flags);

    private static void ScheduleDeleteOnReboot(string path)
    {
        try { MoveFileEx(path, null, 0x4 /* MOVEFILE_DELAY_UNTIL_REBOOT */); } catch { }
    }
}

// ===================== 确认窗口 =====================

internal sealed class ConfirmForm : Form
{
    private readonly CheckBox _chkDeleteGame;

    public bool DeleteGameData => _chkDeleteGame.Checked;

    public ConfirmForm(string installDir, string? gamePath)
    {
        Text = "卸载 SGCL";
        ClientSize = new Size(500, 352);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.White;
        Font = new Font("Microsoft YaHei UI", 9F);

        var header = new Panel
        {
            Dock = DockStyle.Top,
            Height = 68,
            BackColor = Color.FromArgb(23, 114, 226)
        };

        var iconBox = new PictureBox
        {
            Size = new Size(40, 40),
            Location = new Point(22, 14),
            SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Color.Transparent,
            Image = LoadAppIcon(installDir)
        };
        header.Controls.Add(iconBox);

        var title = new Label
        {
            Text = "卸载 SGCL",
            ForeColor = Color.White,
            Font = new Font("Microsoft YaHei UI", 13F, FontStyle.Bold),
            AutoSize = true,
            Location = new Point(74, 11),
            BackColor = Color.Transparent
        };
        var subtitle = new Label
        {
            Text = "Shining Glow Craft Launcher",
            ForeColor = Color.FromArgb(220, 236, 255),
            Font = new Font("Microsoft YaHei UI", 8.5F),
            AutoSize = true,
            Location = new Point(76, 40),
            BackColor = Color.Transparent
        };
        header.Controls.Add(title);
        header.Controls.Add(subtitle);
        Controls.Add(header);

        var intro = new Label
        {
            Text = "将从本机移除 SGCL 启动器，以下内容会被清理：",
            AutoSize = true,
            Location = new Point(24, 86),
            ForeColor = Color.FromArgb(32, 32, 32)
        };
        Controls.Add(intro);

        var list = new Label
        {
            Text = "•  程序文件（安装目录）\n•  开始菜单与桌面快捷方式\n•  配置与账号缓存\n•  “应用和功能”中的卸载入口",
            AutoSize = true,
            Location = new Point(40, 112),
            ForeColor = Color.FromArgb(70, 70, 70)
        };
        Controls.Add(list);

        var note = new Label
        {
            Text = "游戏文件（存档、模组、资源）默认保留，可勾选一并删除。",
            AutoSize = true,
            Location = new Point(24, 204),
            ForeColor = Color.FromArgb(110, 110, 110)
        };
        Controls.Add(note);

        _chkDeleteGame = new CheckBox
        {
            Text = "同时删除游戏数据（存档、模组等，删除后无法恢复）",
            AutoSize = true,
            Location = new Point(26, 232),
            ForeColor = Color.FromArgb(180, 60, 60)
        };
        Controls.Add(_chkDeleteGame);

        var gameLabel = new Label
        {
            Text = string.IsNullOrWhiteSpace(gamePath) ? "（未检测到已配置的游戏目录）" : "游戏目录：" + gamePath,
            AutoSize = false,
            Size = new Size(450, 20),
            Location = new Point(44, 256),
            ForeColor = Color.FromArgb(150, 150, 150),
            AutoEllipsis = true
        };
        Controls.Add(gameLabel);

        var btnUninstall = new Button
        {
            Text = "开始卸载",
            Size = new Size(112, 34),
            Location = new Point(366, 300),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(23, 114, 226),
            ForeColor = Color.White,
            Cursor = Cursors.Hand
        };
        btnUninstall.FlatAppearance.BorderSize = 0;
        btnUninstall.Click += (_, _) =>
        {
            if (_chkDeleteGame.Checked)
            {
                var r = MessageBox.Show("确定要同时删除游戏数据吗？\n存档、模组等将无法恢复。", "再次确认",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (r != DialogResult.Yes) return;
            }
            DialogResult = DialogResult.OK;
            Close();
        };

        var btnCancel = new Button
        {
            Text = "取消",
            Size = new Size(88, 34),
            Location = new Point(266, 300),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(244, 245, 247),
            ForeColor = Color.FromArgb(60, 60, 60),
            Cursor = Cursors.Hand
        };
        btnCancel.FlatAppearance.BorderColor = Color.FromArgb(214, 218, 224);
        btnCancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };

        Controls.Add(btnUninstall);
        Controls.Add(btnCancel);
        AcceptButton = btnUninstall;
        CancelButton = btnCancel;
    }

    private static Image? LoadAppIcon(string installDir)
    {
        try
        {
            string exe = Path.Combine(installDir, "ShiningGlowCraftLauncher.exe");
            if (File.Exists(exe))
            {
                using var ico = Icon.ExtractAssociatedIcon(exe);
                if (ico != null) return ico.ToBitmap();
            }
        }
        catch { }

        try
        {
            return Icon.ExtractAssociatedIcon(Application.ExecutablePath)?.ToBitmap();
        }
        catch
        {
            return null;
        }
    }
}

// ===================== 进度窗口 =====================

internal sealed class ProgressForm : Form
{
    private readonly ProgressBar _bar;
    private readonly Label _status;
    private readonly Action<IProgress<(int Percent, string Text)>> _work;

    public Exception? Error { get; private set; }

    public ProgressForm(Action<IProgress<(int Percent, string Text)>> work)
    {
        _work = work;

        Text = "正在卸载 SGCL";
        ClientSize = new Size(460, 168);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ControlBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.White;
        Font = new Font("Microsoft YaHei UI", 9F);

        var heading = new Label
        {
            Text = "正在卸载 SGCL，请稍候…",
            Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold),
            AutoSize = true,
            Location = new Point(24, 24),
            ForeColor = Color.FromArgb(32, 32, 32)
        };

        _status = new Label
        {
            Text = "准备中…",
            AutoSize = false,
            Size = new Size(412, 20),
            Location = new Point(24, 60),
            ForeColor = Color.FromArgb(100, 100, 100),
            AutoEllipsis = true
        };

        _bar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Value = 0,
            Location = new Point(24, 90),
            Size = new Size(412, 16),
            Style = ProgressBarStyle.Continuous
        };

        Controls.Add(heading);
        Controls.Add(_status);
        Controls.Add(_bar);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);

        var progress = new Progress<(int Percent, string Text)>(p =>
        {
            _bar.Value = Math.Clamp(p.Percent, 0, 100);
            _status.Text = p.Text;
        });

        try
        {
            await Task.Run(() => _work(progress));
            _bar.Value = 100;
            _status.Text = "卸载完成";
        }
        catch (Exception ex)
        {
            Error = ex;
        }

        await Task.Delay(350);
        Close();
    }
}
