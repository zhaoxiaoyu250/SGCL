using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ShiningGlowCraftLauncher.Controls;

/// <summary>PCL 风格的镐子加载动画，可在任意位置复用。</summary>
public partial class PickaxeLoader : UserControl
{
    private static readonly List<WeakReference<PickaxeLoader>> Instances = new();

    private static bool _animationsEnabled = true;

    /// <summary>全局动画开关：关闭时立即停掉所有已在转的实例，而不是等下次可见性变化才停。</summary>
    public static bool AnimationsEnabled
    {
        get => _animationsEnabled;
        set
        {
            _animationsEnabled = value;
            WeakReference<PickaxeLoader>[] snapshot;
            lock (Instances) snapshot = Instances.ToArray();
            foreach (var weak in snapshot)
            {
                if (!weak.TryGetTarget(out var loader)) continue;
                try
                {
                    loader.Dispatcher.Invoke(() =>
                    {
                        if (value && loader.IsVisible) loader.StartAnimation();
                        else loader.StopAnimation();
                    });
                }
                catch { /* 窗口可能正在关闭 */ }
            }
        }
    }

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
        lock (Instances)
        {
            Instances.RemoveAll(w => !w.TryGetTarget(out _));
            Instances.Add(new WeakReference<PickaxeLoader>(this));
        }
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
        // 采矿摆动：绕镐子自身中心来回挥砍（±30°），镐尖沿圆弧运动，
        // 不再是整圈公转（会翻得像转盘），也不是单点钟摆（像椭圆）
        var swing = new DoubleAnimation(-30, 30, TimeSpan.FromMilliseconds(560))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut }
        };
        AxeSpin.BeginAnimation(RotateTransform.AngleProperty, swing);
    }

    private void StopAnimation()
    {
        AxeSpin.BeginAnimation(RotateTransform.AngleProperty, null);
    }
}
