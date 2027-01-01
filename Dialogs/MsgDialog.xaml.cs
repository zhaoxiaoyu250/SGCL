using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ShiningGlowCraftLauncher.Dialogs;

/// <summary>
/// 主题化消息框（XAML 定义，跟随深浅色主题），替代系统 MessageBox.Show 的白色弹窗。
/// 结构参考 InputDialog：WindowStyle=None + RootBorder 拖拽。
/// </summary>
public partial class MsgDialog : Window
{
    /// <summary>用户选择的结果；直接关窗（Esc/右上角）时为 None。</summary>
    public MessageBoxResult Result { get; private set; } = MessageBoxResult.None;

    private readonly MessageBoxButton _button;

    public MsgDialog(string title, string message,
                     MessageBoxButton button = MessageBoxButton.OK,
                     MessageBoxImage icon = MessageBoxImage.None)
    {
        InitializeComponent();
        _button = button;
        Title = title;
        TxtTitle.Text = title;
        TxtMessage.Text = message;

        switch (button)
        {
            case MessageBoxButton.YesNo:
                BtnPrimary.Content = "是";
                BtnSecondary.Content = "否";
                BtnSecondary.Visibility = Visibility.Visible;
                break;
            case MessageBoxButton.OKCancel:
                BtnPrimary.Content = "确定";
                BtnSecondary.Content = "取消";
                BtnSecondary.Visibility = Visibility.Visible;
                break;
            default: // OK
                BtnPrimary.Content = "确定";
                break;
        }

        var (glyph, brushKey) = IconFor(icon);
        if (glyph.Length > 0)
        {
            TxtIcon.Text = glyph;
            TxtIcon.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
            TxtIcon.Visibility = Visibility.Visible;
        }

        Loaded += (_, _) => BtnPrimary.Focus();
    }

    /// <summary>图标类型 → 文字符号与主题画刷 key（不画图标）。</summary>
    private static (string Glyph, string BrushKey) IconFor(MessageBoxImage icon) => icon switch
    {
        MessageBoxImage.Information or MessageBoxImage.Asterisk => ("ℹ", "AccentText"),
        MessageBoxImage.Warning or MessageBoxImage.Exclamation => ("⚠", "WarningTextColor"),
        MessageBoxImage.Error or MessageBoxImage.Hand or MessageBoxImage.Stop => ("✖", "DangerTextColor"),
        MessageBoxImage.Question => ("?", "AccentText"),
        _ => (string.Empty, "AccentText"),
    };

    private void RootBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Enter 由 BtnPrimary 的 IsDefault 处理；Esc = 取消（OKCancel）或关闭
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (_button == MessageBoxButton.OKCancel)
                Complete(MessageBoxResult.Cancel);
            else
                Close();
        }
    }

    private void BtnPrimary_Click(object sender, RoutedEventArgs e)
    {
        Complete(_button == MessageBoxButton.YesNo ? MessageBoxResult.Yes : MessageBoxResult.OK);
    }

    private void BtnSecondary_Click(object sender, RoutedEventArgs e)
    {
        Complete(_button == MessageBoxButton.YesNo ? MessageBoxResult.No : MessageBoxResult.Cancel);
    }

    private void Complete(MessageBoxResult result)
    {
        Result = result;
        Close();
    }

    /// <summary>
    /// 静态入口：owner 为 null 时回退到主窗口；主窗口不存在或不可见时居中于屏幕。
    /// </summary>
    public static MessageBoxResult Show(Window? owner, string text, string title,
                                        MessageBoxButton btn = MessageBoxButton.OK,
                                        MessageBoxImage icon = MessageBoxImage.None)
    {
        owner ??= Application.Current?.MainWindow;
        var dlg = new MsgDialog(title, text, btn, icon);
        if (owner is { IsVisible: true } &&
            owner.Dispatcher == System.Windows.Threading.Dispatcher.CurrentDispatcher)
        {
            dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            dlg.Owner = owner;
        }
        else
        {
            dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        dlg.ShowDialog();
        return dlg.Result;
    }
}
