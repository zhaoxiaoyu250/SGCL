using System.Windows;
using System.Windows.Media;
using ShiningGlowCraftLauncher.Models;

namespace ShiningGlowCraftLauncher.Services;

/// <summary>主题色切换：实时更新 Application 资源，驱动全界面 DynamicResource 换肤。</summary>
public static class ThemeService
{
    public static string DefaultColor => "#1772E2";

    public static void Apply(string colorHex)
    {
        if (string.IsNullOrWhiteSpace(colorHex))
            colorHex = DefaultColor;

        var app = Application.Current;
        if (app is null) return;

        Color color;
        try { color = (Color)ColorConverter.ConvertFromString(colorHex); }
        catch { color = (Color)ColorConverter.ConvertFromString(DefaultColor); }
        var accent = new SolidColorBrush(Color.FromArgb(0x1A, color.R, color.G, color.B));
        accent.Freeze(); // 冻结后可跨线程访问，且渲染更高效
        var main = new SolidColorBrush(color);
        main.Freeze();
        app.Resources["ThemeColor"] = main;
        // 派生：低透明度强调色（头像底、选中/悬停背景），跟随主题
        app.Resources["AccentLight"] = accent;
        app.Resources["HoverColor"] = accent;
    }

    public static void ApplyFromConfig(AppConfig config) => Apply(config.ThemeColor);

    public static void SaveAndApply(AppConfig config, string colorHex)
    {
        config.ThemeColor = colorHex;
        Apply(colorHex);
    }
}
