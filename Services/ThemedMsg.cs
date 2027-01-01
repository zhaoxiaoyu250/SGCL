using System;
using System.Windows;
using ShiningGlowCraftLauncher.Dialogs;

namespace ShiningGlowCraftLauncher.Services;

/// <summary>
/// 主题化消息框门面：签名对齐 MessageBox.Show 常用重载，便于批量替换调用点。
/// 内部转调 MsgDialog；主题资源尚未就绪或弹窗异常时（如启动早期未处理异常兜底）
/// 回退到系统原生 MessageBox，保证提示不丢失。
/// </summary>
public static class ThemedMsg
{
    public static MessageBoxResult Show(string text, string title)
        => ShowCore(null, text, title, MessageBoxButton.OK, MessageBoxImage.None);

    public static MessageBoxResult Show(string text, string title, MessageBoxButton button)
        => ShowCore(null, text, title, button, MessageBoxImage.None);

    public static MessageBoxResult Show(string text, string title, MessageBoxButton button, MessageBoxImage icon)
        => ShowCore(null, text, title, button, icon);

    // 带 owner 的重载：对应 MessageBox.Show(owner, ...) 形式（调用点以 this 作首参）
    public static MessageBoxResult Show(Window owner, string text, string title)
        => ShowCore(owner, text, title, MessageBoxButton.OK, MessageBoxImage.None);

    public static MessageBoxResult Show(Window owner, string text, string title, MessageBoxButton button)
        => ShowCore(owner, text, title, button, MessageBoxImage.None);

    public static MessageBoxResult Show(Window owner, string text, string title, MessageBoxButton button, MessageBoxImage icon)
        => ShowCore(owner, text, title, button, icon);

    private static MessageBoxResult ShowCore(Window? owner, string text, string title,
                                             MessageBoxButton button, MessageBoxImage icon)
    {
        try
        {
            return MsgDialog.Show(owner, text, title, button, icon);
        }
        catch (Exception)
        {
            // 兜底：回退原生弹窗（不带 owner，避免窗口句柄未就绪时再次抛异常）
            return System.Windows.MessageBox.Show(text, title, button, icon);
        }
    }
}
