using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using ShiningGlowCraftLauncher.Models;

namespace ShiningGlowCraftLauncher.Services;

/// <summary>
/// 外观主题服务：支持浅色 / 深色 / 跟随系统。
/// 浅色模式下按用户选择的主题色换肤；深色模式下主题色固定为黑色，其余界面元素切换为灰阶。
/// 实时更新 Application 资源，驱动全界面 DynamicResource 换肤。
/// </summary>
public static class ThemeService
{
    public const string ModeSystem = "system";
    public const string ModeLight = "light";
    public const string ModeDark = "dark";

    public static string DefaultColor => "#1772E2";

    /// <summary>当前实际生效的外观是否为深色。</summary>
    public static bool IsDark { get; private set; }

    /// <summary>主题应用完成（含跟随系统自动切换）后触发，用于刷新界面提示。</summary>
    public static event Action? Applied;

    private static bool _watching;
    private static AppConfig? _watchedConfig;

    /// <summary>用户自定义的侧边栏/顶栏背景色（#RRGGBB）；空串表示跟随外观模式默认。</summary>
    private static string _sideBarColor = string.Empty;

    /// <summary>读取系统当前是否为深色应用模式（注册表 AppsUseLightTheme = 0）。</summary>
    public static bool IsSystemDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int value) return value == 0;
        }
        catch { /* 读取失败按浅色处理 */ }
        return false;
    }

    public static string NormalizeMode(string? mode) => mode is ModeLight or ModeDark ? mode! : ModeSystem;

    public static bool ResolveIsDark(string? mode) => NormalizeMode(mode) switch
    {
        ModeDark => true,
        ModeLight => false,
        _ => IsSystemDark()
    };

    public static void Apply(AppConfig config)
    {
        config.SideBarColor ??= string.Empty;
        _sideBarColor = config.SideBarColor;
        Apply(config.ThemeColor, config.ThemeMode);
        WatchSystem(config);
    }

    public static void ApplyFromConfig(AppConfig config) => Apply(config);

    public static void Apply(string colorHex, string? mode = ModeSystem)
    {
        var app = Application.Current;
        if (app is null) return;

        if (string.IsNullOrWhiteSpace(colorHex))
            colorHex = DefaultColor;

        Color color;
        try { color = (Color)ColorConverter.ConvertFromString(colorHex); }
        catch { color = (Color)ColorConverter.ConvertFromString(DefaultColor); }

        IsDark = ResolveIsDark(mode);
        if (IsDark) ApplyDark(app);
        else ApplyLight(app, color);

        try { Applied?.Invoke(); } catch { /* 界面提示刷新失败不影响换肤 */ }
    }

    private static void ApplyLight(Application app, Color color)
    {
        var rgb = $"{color.R:X2}{color.G:X2}{color.B:X2}";
        SetBrush(app, "ThemeColor", $"#{rgb}");
        SetBrush(app, "AccentText", $"#{rgb}");
        SetBrush(app, "AccentLight", $"#1A{rgb}");
        SetBrush(app, "HoverColor", $"#1A{rgb}");
        // 浅色模式内容区为中性浅灰（页面颜色不可修改）
        SetBrush(app, "LightBgColor", "#F2F3F5");
        SetBrush(app, "CardBgColor", "#FFFFFF");
        SetBrush(app, "CardHoverColor", "#FBFDFF");
        SetBrush(app, "TextPrimary", "#333333");
        SetBrush(app, "TextSecondary", "#888888");
        SetBrush(app, "TextMutedColor", "#999999");
        SetBrush(app, "BorderColor", "#E6ECF5");
        SetBrush(app, "ControlBorderColor", "#D0D7E5");
        SetBrush(app, "ControlBgColor", "#FFFFFF");
        SetBrush(app, "SubtleBgColor", "#F0F0F0");
        SetBrush(app, "DangerBgColor", "#FFF0F0");
        SetBrush(app, "DangerBorderColor", "#FFCCCC");
        SetBrush(app, "DangerTextColor", "#DC2626");
        SetBrush(app, "ScrollThumbColor", "#CCCCCC");
        SetBrush(app, "ProgressTrackColor", "#E3EBF5");
        SetBrush(app, "ToolTipBgColor", "#FFFFFF");
        SetBrush(app, "ToolTipBorderColor", "#D8E2EF");
        SetBrush(app, "WarningTextColor", "#C05621");
        SetBrush(app, "OnlineColor", "#16A34A");
        SetBrush(app, "OfflineColor", "#9CA3AF");
        ApplySideBar(app, "#FFFFFF");
    }

    private static void ApplyDark(Application app)
    {
        // 深色（月亮模式）：侧边栏/顶部栏为深灰，内容区为浅灰，卡片再浅一阶
        SetBrush(app, "ThemeColor", "#2B2B2B");
        SetBrush(app, "AccentText", "#D9D9D9");
        SetBrush(app, "AccentLight", "#22FFFFFF");
        SetBrush(app, "HoverColor", "#3A3A3A");
        SetBrush(app, "LightBgColor", "#3A3A3A");
        SetBrush(app, "CardBgColor", "#454545");
        SetBrush(app, "CardHoverColor", "#4E4E4E");
        SetBrush(app, "TextPrimary", "#F2F2F2");
        SetBrush(app, "TextSecondary", "#C4C4C4");
        SetBrush(app, "TextMutedColor", "#9E9E9E");
        SetBrush(app, "BorderColor", "#555555");
        SetBrush(app, "ControlBorderColor", "#666666");
        SetBrush(app, "ControlBgColor", "#4E4E4E");
        SetBrush(app, "SubtleBgColor", "#525252");
        SetBrush(app, "DangerBgColor", "#5C3232");
        SetBrush(app, "DangerBorderColor", "#8A4545");
        SetBrush(app, "DangerTextColor", "#FF9A9A");
        SetBrush(app, "ScrollThumbColor", "#6A6A6A");
        SetBrush(app, "ProgressTrackColor", "#555555");
        SetBrush(app, "ToolTipBgColor", "#333333");
        SetBrush(app, "ToolTipBorderColor", "#4D4D4D");
        SetBrush(app, "WarningTextColor", "#E8A66A");
        SetBrush(app, "OnlineColor", "#4ADE80");
        SetBrush(app, "OfflineColor", "#8A8A8A");
        ApplySideBar(app, "#2B2B2B");
    }

    /// <summary>
    /// 侧边栏/顶栏专用画刷：背景取用户自定义色（非法或为空时用模式默认色），
    /// 前景按背景亮度自动取深/浅，保证文字与图标始终可读。
    /// </summary>
    private static void ApplySideBar(Application app, string defaultHex)
    {
        var hex = defaultHex;
        if (!string.IsNullOrWhiteSpace(_sideBarColor))
        {
            try
            {
                var parsed = (Color)ColorConverter.ConvertFromString(_sideBarColor);
                hex = $"#{parsed.R:X2}{parsed.G:X2}{parsed.B:X2}";
            }
            catch { /* 非法自定义色回退模式默认 */ }
        }
        SetBrush(app, "SideBarBg", hex);
        SetBrush(app, "SideBarFg", Luminance(hex) > 0.6 ? "#333333" : "#FFFFFF");
    }

    /// <summary>感知亮度（0~1）：0.299R + 0.587G + 0.114B。</summary>
    private static double Luminance(string hex)
    {
        try
        {
            var c = (Color)ColorConverter.ConvertFromString(hex);
            return (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
        }
        catch { return 0; }
    }

    private static void SetBrush(Application app, string key, string hex)
    {
        try
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze(); // 冻结后可跨线程访问，且渲染更高效
            app.Resources[key] = brush;
        }
        catch { /* 非法颜色忽略，保留原画刷 */ }
    }

    public static void SaveAndApply(AppConfig config, string colorHex)
    {
        config.ThemeColor = colorHex;
        Apply(config);
    }

    public static void SaveAndApplyMode(AppConfig config, string mode)
    {
        config.ThemeMode = NormalizeMode(mode);
        Apply(config);
    }

    /// <summary>保存并应用自定义侧边栏颜色；空串表示恢复跟随外观模式的默认色。</summary>
    public static void SaveAndApplySideBarColor(AppConfig config, string hexOrEmpty)
    {
        config.SideBarColor = hexOrEmpty ?? string.Empty;
        Apply(config);
    }

    // ===== 跟随系统：监听系统浅色/深色切换 =====

    private static void WatchSystem(AppConfig config)
    {
        _watchedConfig = config;
        if (_watching) return;
        _watching = true;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    public static void StopWatching()
    {
        if (!_watching) return;
        _watching = false;
        _watchedConfig = null;
        try { SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged; } catch { }
    }

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle))
            return;
        var config = _watchedConfig;
        if (config is null || NormalizeMode(config.ThemeMode) != ModeSystem) return;
        if (IsSystemDark() == IsDark) return;

        var app = Application.Current;
        if (app is null) return;
        app.Dispatcher.BeginInvoke(new Action(() => Apply(config.ThemeColor, config.ThemeMode)));
    }
}
