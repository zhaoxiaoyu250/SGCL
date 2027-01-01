using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;
using ShiningGlowCraftLauncher.Services;

namespace ShiningGlowCraftLauncher.Dialogs;

/// <summary>
/// 游戏崩溃分析窗口（自绘无边框，跟随主题）：展示 CrashDiagnosis 的诊断结论、
/// 日志关键片段，并提供打开崩溃报告 / 日志文件夹 / 复制诊断信息的操作。
/// </summary>
public partial class CrashAnalysisWindow : Window
{
    private readonly CrashReport _report;
    private readonly string? _logDir;

    public CrashAnalysisWindow(string version, int? exitCode, CrashReport report)
    {
        InitializeComponent();
        _report = report;

        TxtSubtitle.Text = exitCode.HasValue
            ? $"版本 {version} 异常退出（退出码 {exitCode}）"
            : string.IsNullOrWhiteSpace(version) ? "历史崩溃记录" : $"版本 {version} · 历史崩溃记录";

        if (report.Findings is { Count: > 0 })
        {
            for (var i = 0; i < report.Findings.Count; i++)
                PanelFindings.Children.Add(BuildFindingCard(report.Findings[i], i == 0));
        }
        else
        {
            TxtFindingsHeader.Visibility = Visibility.Collapsed;
            TxtEmpty.Visibility = Visibility.Visible;
        }

        if (!string.IsNullOrWhiteSpace(report.Excerpt))
        {
            TxtExcerpt.Text = report.Excerpt;
            SectionExcerpt.Visibility = Visibility.Visible;
        }

        BtnOpenReport.IsEnabled = !string.IsNullOrEmpty(report.CrashReportPath) && File.Exists(report.CrashReportPath);
        _logDir = report.CrashReportPath != null ? System.IO.Path.GetDirectoryName(report.CrashReportPath)
                : report.LogPath != null ? System.IO.Path.GetDirectoryName(report.LogPath) : null;
        BtnOpenLogFolder.IsEnabled = _logDir != null && Directory.Exists(_logDir);
    }

    /// <summary>单条诊断卡片：警示圆点（首条红、其余橙）+ 标题 + 建议正文。</summary>
    private Border BuildFindingCard(CrashFinding finding, bool isPrimary)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 12, 14, 12),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 10)
        };
        card.SetResourceReference(Border.BackgroundProperty, "CardBgColor");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderColor");

        var dot = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        dot.SetResourceReference(Shape.FillProperty, isPrimary ? "DangerTextColor" : "WarningTextColor");

        var title = new TextBlock
        {
            Text = finding.Title,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");

        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(dot);
        head.Children.Add(title);

        var suggestion = new TextBlock
        {
            Text = finding.Suggestion,
            FontSize = 13,
            Margin = new Thickness(16, 6, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };
        suggestion.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");

        var body = new StackPanel();
        body.Children.Add(head);
        body.Children.Add(suggestion);
        card.Child = body;
        return card;
    }

    private void RootBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void BtnOpenReport_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_report.CrashReportPath)) return;
        try
        {
            Process.Start(new ProcessStartInfo(_report.CrashReportPath) { UseShellExecute = true });
        }
        catch { }
    }

    private void BtnOpenLogFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_logDir == null) return;
        try
        {
            Process.Start(new ProcessStartInfo(_logDir) { UseShellExecute = true });
        }
        catch { }
    }

    private void BtnCopy_Click(object sender, RoutedEventArgs e)
    {
        var sb = new StringBuilder();
        sb.AppendLine("游戏崩溃分析");
        sb.AppendLine(TxtSubtitle.Text);
        sb.AppendLine();
        foreach (var f in _report.Findings)
        {
            sb.AppendLine("● " + f.Title);
            sb.AppendLine("  " + f.Suggestion);
            sb.AppendLine();
        }
        if (!string.IsNullOrWhiteSpace(_report.Excerpt))
        {
            sb.AppendLine("日志关键片段：");
            sb.AppendLine(_report.Excerpt);
        }
        try { Clipboard.SetText(sb.ToString()); } catch { }
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>便捷入口：exitCode 为 null 时副标题显示“历史崩溃记录”。</summary>
    public static void Show(Window owner, string version, int? exitCode, CrashReport report)
    {
        var win = new CrashAnalysisWindow(version, exitCode, report) { Owner = owner };
        win.ShowDialog();
    }
}
