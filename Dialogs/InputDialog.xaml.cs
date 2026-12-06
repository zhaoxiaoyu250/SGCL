using System.Windows;
using System.Windows.Input;

namespace ShiningGlowCraftLauncher.Dialogs;

/// <summary>
/// 通用文本输入对话框（XAML 定义，跟随主题色）。
/// 替换原先用 C# 代码硬编码拼界面的 InternalInputDialog。
/// </summary>
public partial class InputDialog : Window
{
    public string? Result { get; private set; }

    public InputDialog(string title, string prompt, string defaultValue = "")
    {
        InitializeComponent();
        TxtTitle.Text = title;
        TxtPrompt.Text = prompt;
        TxtInput.Text = defaultValue;
        Loaded += (_, _) =>
        {
            TxtInput.Focus();
            TxtInput.SelectAll();
        };
    }

    private void RootBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void TxtInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            BtnOk_Click(sender, e);
        }
        else if (e.Key == Key.Escape)
        {
            BtnCancel_Click(sender, e);
        }
    }

    private void BtnOk_Click(object sender, RoutedEventArgs e)
    {
        Result = TxtInput.Text;
        DialogResult = true;
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        Result = null;
        DialogResult = false;
    }

    /// <summary>便捷显示：返回输入文本，取消返回 null。</summary>
    public static string? Show(Window owner, string title, string prompt, string defaultValue = "")
    {
        var dlg = new InputDialog(title, prompt, defaultValue) { Owner = owner };
        return dlg.ShowDialog() == true ? dlg.Result : null;
    }
}
