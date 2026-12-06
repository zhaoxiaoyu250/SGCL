using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ShiningGlowCraftLauncher.Controls;

/// <summary>PCL 风格的镐子加载动画，可在任意位置复用。</summary>
public partial class PickaxeLoader : UserControl
{
    public static bool AnimationsEnabled { get; set; } = true;

    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(nameof(Text), typeof(string), typeof(PickaxeLoader),
            new PropertyMetadata("正在加载...", OnTextChanged));

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public PickaxeLoader()
    {
        InitializeComponent();
        Loaded += (_, _) => StartAnimation();
        Unloaded += (_, _) => StopAnimation();
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true) StartAnimation();
        };
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is PickaxeLoader loader)
            loader.Label.Text = e.NewValue as string ?? "";
    }

    private void StartAnimation()
    {
        if (!AnimationsEnabled)
        {
            StopAnimation();
            return;
        }
        var swing = new DoubleAnimation(-22, 26, TimeSpan.FromMilliseconds(320))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut }
        };
        AxeRotate.BeginAnimation(RotateTransform.AngleProperty, swing);
    }

    private void StopAnimation()
    {
        AxeRotate.BeginAnimation(RotateTransform.AngleProperty, null);
    }
}
