using System;
using System.Windows;
using ShiningGlowCraftLauncher.Services;

namespace ShiningGlowCraftLauncher;

public partial class App : Application
{
    /// <summary>
    /// 命令行/协议启动时指定的版本：
    ///   SGCL.exe --launch 1.20.1
    ///   SGCL.exe sgcl://launch/1.20.1
    /// 供快捷方式与第三方工具调用；未指定时为 null。
    /// </summary>
    public static string? StartupLaunchVersion { get; private set; }

    public static string CrashLogPath =>
        System.IO.Path.Combine(Services.ConfigService.UserDataDir, "launcher-crash.log");

    private static void WriteCrashLog(Exception ex)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Services.ConfigService.UserDataDir);
            System.IO.File.AppendAllText(CrashLogPath,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n\n");
        }
        catch { /* 日志写入失败不影响退出流程 */ }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 启动器自身异常：写入本地日志并提示，避免进程无声消失
        string? lastErrorKey = null;
        DateTime lastErrorAt = DateTime.MinValue;
        DispatcherUnhandledException += (_, args) =>
        {
            WriteCrashLog(args.Exception);
            // 同一异常短时间内去重：定时器回调连环抛错时不叠崩溃框
            var key = args.Exception.GetType().FullName + "|" + args.Exception.Message;
            var now = DateTime.Now;
            args.Handled = true;
            if (key == lastErrorKey && (now - lastErrorAt).TotalSeconds < 10) return;
            lastErrorKey = key;
            lastErrorAt = now;
            ThemedMsg.Show("启动器出现异常，详情已写入日志：\n" + CrashLogPath + "\n\n" + args.Exception.Message,
                "启动器错误", MessageBoxButton.OK, MessageBoxImage.Error);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) WriteCrashLog(ex);
        };

        for (var i = 0; i < e.Args.Length; i++)
        {
            var arg = e.Args[i];
            if ((arg.Equals("--launch", StringComparison.OrdinalIgnoreCase) ||
                 arg.Equals("-l", StringComparison.OrdinalIgnoreCase)) && i + 1 < e.Args.Length)
            {
                StartupLaunchVersion = e.Args[i + 1];
            }
            else if (arg.StartsWith("sgcl://", StringComparison.OrdinalIgnoreCase))
            {
                var rest = arg["sgcl://".Length..];
                if (rest.StartsWith("launch/", StringComparison.OrdinalIgnoreCase))
                    StartupLaunchVersion = Uri.UnescapeDataString(rest["launch/".Length..].TrimEnd('/'));
            }
        }
    }
}
