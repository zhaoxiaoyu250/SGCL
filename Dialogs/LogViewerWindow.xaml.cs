using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ShiningGlowCraftLauncher.Services;

namespace ShiningGlowCraftLauncher.Dialogs;

/// <summary>
/// 实时日志查看器：定时读取 latest.log，支持关键词过滤、ERROR 计数、复制与另存。
/// 只读取末尾 300 KB，避免大日志占用内存。
/// </summary>
public partial class LogViewerWindow : Window
{
    private const long MaxReadBytes = 300 * 1024;
    private readonly DispatcherTimer _timer;
    private string _fullText = "";
    private DateTime _lastWrite = DateTime.MinValue;
    private long _lastLength = -1;

    public string LogPath { get; }

    public LogViewerWindow(string logPath)
    {
        InitializeComponent();
        LogPath = logPath;
        TxtLogPath.Text = logPath;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _timer.Tick += (_, _) => ReloadIfChanged();
        Loaded += (_, _) => { ReloadIfChanged(force: true); _timer.Start(); };
        Closed += (_, _) => _timer.Stop();
    }

    private void ReloadIfChanged(bool force = false)
    {
        try
        {
            if (!File.Exists(LogPath))
            {
                TxtLog.Text = "尚未生成日志文件。启动一次游戏后这里会实时显示。";
                TxtStats.Text = "日志不存在";
                return;
            }

            var info = new FileInfo(LogPath);
            if (!force && info.LastWriteTime == _lastWrite && info.Length == _lastLength) return;

            // 先读取、成功后再提交水位：若 ReadTail 抛异常（共享冲突等），
            // 水位保持旧值，下一个 tick 仍会重试，避免界面永远停在旧内容
            var newWrite = info.LastWriteTime;
            var newLength = info.Length;
            _fullText = ReadTail(LogPath, MaxReadBytes);
            _lastWrite = newWrite;
            _lastLength = newLength;
            ApplyFilter();
        }
        catch (Exception ex)
        {
            TxtStats.Text = "读取失败：" + ex.Message;
        }
    }

    /// <summary>只读末尾若干字节，允许游戏同时写入。</summary>
    private static string ReadTail(string path, long maxBytes)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (fs.Length <= maxBytes)
        {
            using var reader = new StreamReader(fs, Encoding.UTF8);
            return reader.ReadToEnd();
        }

        fs.Seek(-maxBytes, SeekOrigin.End);
        using var reader2 = new StreamReader(fs, Encoding.UTF8);
        return "…（已截取文件末尾部分）\n" + reader2.ReadToEnd();
    }

    private void ApplyFilter()
    {
        var keyword = TxtSearch.Text.Trim();
        var text = keyword.Length == 0
            ? _fullText
            : string.Join("\n", _fullText.Split('\n')
                .Where(l => l.Contains(keyword, StringComparison.OrdinalIgnoreCase)));

        TxtLog.Text = text;

        var errors = _fullText.Split('\n').Count(l => l.Contains("ERROR", StringComparison.OrdinalIgnoreCase)
                                                   || l.Contains("FATAL", StringComparison.OrdinalIgnoreCase));
        TxtStats.Text = $"共 {_fullText.Length} 字符 · 错误行 {errors} 行" + (keyword.Length > 0 ? $" · 过滤「{keyword}」" : "");

        if (ChkAutoScroll.IsChecked == true)
        {
            TxtLog.CaretIndex = TxtLog.Text.Length;
            TxtLog.ScrollToEnd();
        }
    }

    private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void BtnRefresh_Click(object sender, RoutedEventArgs e) => ReloadIfChanged(force: true);

    private void BtnCopy_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(TxtLog.Text); TxtStats.Text = "已复制到剪贴板"; }
        catch { ThemedMsg.Show("复制失败，剪贴板可能被占用。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "保存日志",
            Filter = "日志文件|*.log|文本文件|*.txt",
            FileName = "SGCL-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log"
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, TxtLog.Text, Encoding.UTF8);
            TxtStats.Text = "已保存：" + dlg.FileName;
        }
        catch (Exception ex)
        {
            ThemedMsg.Show("保存失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnOpenDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = Path.GetDirectoryName(LogPath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch { }
    }
}
