using System.IO;
using System.IO.Compression;
using System.Management;
using System.Text;
using Microsoft.Win32;

namespace ShiningGlowCraftLauncher.Services;

/// <summary>
/// 一键诊断报告：把系统信息、.NET 版本、Java、显卡与最近日志打包成 zip，
/// 方便用户反馈问题时直接附上。绝不包含微软账号令牌等敏感信息。
/// </summary>
public static class DiagnosticsService
{
    public static string Build(string gamePath, string? version)
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        if (!Directory.Exists(dir)) dir = ConfigService.UserDataDir;

        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var zipPath = Path.Combine(dir, $"SGCL-诊断报告-{stamp}.zip");

        Directory.CreateDirectory(ConfigService.UserDataDir);
        var tempDir = Path.Combine(Path.GetTempPath(), "sgcl-diag-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var systemInfo = BuildSystemInfo(gamePath, version);

            // 只拷贝日志，不带配置与账号缓存。游戏运行时持有 latest.log 写句柄，
            // File.Copy 的 FileShare.Read 会共享冲突，必须用 FileShare.ReadWrite 流式拷贝
            var mainLog = Path.Combine(gamePath, "logs", "latest.log");
            if (!TryStreamCopy(mainLog, Path.Combine(tempDir, "latest.log")) && File.Exists(mainLog))
                systemInfo += "latest.log 读取失败（可能被游戏进程占用），诊断包未包含该日志。" + Environment.NewLine;
            if (!string.IsNullOrWhiteSpace(version))
                TryStreamCopy(Path.Combine(gamePath, "versions", version, "logs", "latest.log"), Path.Combine(tempDir, "latest-version.log"));

            var crashDir = Path.Combine(gamePath, "crash-reports");
            if (Directory.Exists(crashDir))
            {
                foreach (var f in new DirectoryInfo(crashDir).GetFiles("crash-*.txt")
                             .OrderByDescending(x => x.LastWriteTime).Take(3))
                    TryCopy(f.FullName, Path.Combine(tempDir, f.Name));
            }

            File.WriteAllText(Path.Combine(tempDir, "系统信息.txt"), systemInfo, Encoding.UTF8);

            ZipFile.CreateFromDirectory(tempDir, zipPath);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }

        return zipPath;
    }

    private static string BuildSystemInfo(string gamePath, string? version)
    {
        var sb = new StringBuilder();
        sb.AppendLine("SGCL 诊断报告");
        sb.AppendLine("生成时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        sb.AppendLine("启动器版本：" + AppInfo.Version);
        sb.AppendLine("系统：" + Environment.OSVersion + " (" + (Environment.Is64BitOperatingSystem ? "64 位" : "32 位") + ")");
        sb.AppendLine(".NET：" + Environment.Version);
        sb.AppendLine("游戏目录：" + gamePath);
        sb.AppendLine("当前版本：" + (version ?? "未选择"));
        sb.AppendLine("物理内存：" + GetTotalMemoryMb() + " MB");
        sb.AppendLine();

        sb.AppendLine("显卡：");
        foreach (var gpu in GetWmiValues("Win32_VideoController", "Name")) sb.AppendLine("  " + gpu);
        sb.AppendLine();

        sb.AppendLine("已检测到的 Java：");
        foreach (var java in JavaLocator.FindAll())
            sb.AppendLine("  " + java);
        sb.AppendLine();

        sb.AppendLine("已安装 .NET 桌面运行时：");
        foreach (var v in GetDotNetDesktopVersions()) sb.AppendLine("  " + v);

        return sb.ToString();
    }

    private static long GetTotalMemoryMb()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem");
            foreach (var o in searcher.Get())
                return Convert.ToInt64(o["TotalPhysicalMemory"]) / 1024 / 1024;
        }
        catch { }
        return 0;
    }

    private static IEnumerable<string> GetWmiValues(string cls, string prop)
    {
        var list = new List<string>();
        try
        {
            using var searcher = new ManagementObjectSearcher($"SELECT {prop} FROM {cls}");
            foreach (var o in searcher.Get())
            {
                var v = o[prop]?.ToString();
                if (!string.IsNullOrWhiteSpace(v)) list.Add(v!);
            }
        }
        catch { }
        return list;
    }

    private static IEnumerable<string> GetDotNetDesktopVersions()
    {
        var list = new List<string>();
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App");
            if (key != null) list.AddRange(key.GetSubKeyNames());
        }
        catch { }
        return list;
    }

    private static void TryCopy(string from, string to)
    {
        try { if (File.Exists(from)) File.Copy(from, to, true); } catch { }
    }

    /// <summary>流式拷贝：以 FileShare.ReadWrite 打开源文件，游戏持有写句柄时也能读取；返回是否成功。</summary>
    private static bool TryStreamCopy(string from, string to)
    {
        try
        {
            if (!File.Exists(from)) return false;
            using var src = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var dst = new FileStream(to, FileMode.Create, FileAccess.Write, FileShare.None);
            src.CopyTo(dst, AppInfo.DownloadBufferSize);
            return true;
        }
        catch { return false; }
    }
}
