using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace ShiningGlowCraftLauncher.Services;

/// <summary>
/// 界面动画库：集中实现 56 种动画效果（A01–A56），全部受「启用界面动画」开关统一控制。
/// 设计原则：动画只做锦上添花——关闭后元素立即到达终态，功能完全不受影响。
/// 所有动画先写入终态（基值），再以 FillBehavior.Stop 从起始值过渡，避免结束后跳变。
/// </summary>
public static class UiAnimations
{
    /// <summary>全局开关，由 MainWindow 同步设置页勾选状态。</summary>
    public static bool Enabled { get; set; } = true;

    private static readonly IEasingFunction EaseOut = new CubicEase { EasingMode = EasingMode.EaseOut };
    private static readonly IEasingFunction EaseInOut = new QuadraticEase { EasingMode = EasingMode.EaseInOut };
    private static readonly IEasingFunction EaseIn = new CubicEase { EasingMode = EasingMode.EaseIn };

    // ===================== 基础设施 =====================

    /// <summary>确保元素带有 Scale/Rotate/Translate 三段式变换组，避免不同类型的动画互相覆盖。</summary>
    private static TransformGroup EnsureGroup(FrameworkElement el)
    {
        if (el.RenderTransform is TransformGroup g
            && g.Children.Count >= 3
            && g.Children[0] is ScaleTransform
            && g.Children[1] is RotateTransform
            && g.Children[2] is TranslateTransform)
            return g;

        var group = new TransformGroup();
        group.Children.Add(new ScaleTransform(1, 1));
        group.Children.Add(new RotateTransform(0));
        group.Children.Add(new TranslateTransform(0, 0));
        el.RenderTransform = group;
        if (el.RenderTransformOrigin == new Point(0, 0))
            el.RenderTransformOrigin = new Point(0.5, 0.5);
        return group;
    }

    private static ScaleTransform Sc(FrameworkElement el) => (ScaleTransform)EnsureGroup(el).Children[0];
    private static RotateTransform Ro(FrameworkElement el) => (RotateTransform)EnsureGroup(el).Children[1];
    private static TranslateTransform Tr(FrameworkElement el) => (TranslateTransform)EnsureGroup(el).Children[2];

    private static void AnimTo(IAnimatable target, DependencyProperty prop, double from, double to,
        double ms, IEasingFunction? ease = null, double delayMs = 0)
    {
        var a = new DoubleAnimation(from, to, new Duration(TimeSpan.FromMilliseconds(ms)))
        {
            BeginTime = TimeSpan.FromMilliseconds(delayMs),
            EasingFunction = ease ?? EaseOut,
            FillBehavior = FillBehavior.Stop
        };
        target.BeginAnimation(prop, a);
    }

    private static void Loop(IAnimatable target, DependencyProperty prop, double from, double to,
        double ms, bool autoReverse = true)
    {
        var a = new DoubleAnimation(from, to, new Duration(TimeSpan.FromMilliseconds(ms)))
        {
            RepeatBehavior = RepeatBehavior.Forever,
            AutoReverse = autoReverse,
            EasingFunction = EaseInOut
        };
        target.BeginAnimation(prop, a);
    }

    /// <summary>清除元素上的循环动画并回到基值状态（用于关闭动画时的收尾）。</summary>
    public static void StopAll(FrameworkElement el)
    {
        try
        {
            var g = EnsureGroup(el);
            ((ScaleTransform)g.Children[0]).BeginAnimation(ScaleTransform.ScaleXProperty, null);
            ((ScaleTransform)g.Children[0]).BeginAnimation(ScaleTransform.ScaleYProperty, null);
            ((RotateTransform)g.Children[1]).BeginAnimation(RotateTransform.AngleProperty, null);
            ((TranslateTransform)g.Children[2]).BeginAnimation(TranslateTransform.XProperty, null);
            ((TranslateTransform)g.Children[2]).BeginAnimation(TranslateTransform.YProperty, null);
            el.BeginAnimation(UIElement.OpacityProperty, null);
            if (el.Effect is DropShadowEffect fx)
                fx.BeginAnimation(DropShadowEffect.OpacityProperty, null);
        }
        catch
        {
            // 动画收尾失败不应影响业务逻辑
        }
    }

    // ===================== A01–A20：入场与退场 =====================

    /// <summary>A01 淡入</summary>
    public static void FadeIn(FrameworkElement el, double ms = 240)
    {
        el.Opacity = 1;
        if (!Enabled) return;
        AnimTo(el, UIElement.OpacityProperty, 0, 1, ms);
    }

    /// <summary>A02 淡出</summary>
    public static void FadeOut(FrameworkElement el, double ms = 200)
    {
        if (!Enabled) { el.Opacity = 0; return; }
        el.Opacity = 0;
        AnimTo(el, UIElement.OpacityProperty, 1, 0, ms);
    }

    /// <summary>A03 从左侧滑入</summary>
    public static void SlideInLeft(FrameworkElement el, double distance = 48, double ms = 300)
        => SlideIn(el, -distance, 0, ms);

    /// <summary>A04 从右侧滑入</summary>
    public static void SlideInRight(FrameworkElement el, double distance = 48, double ms = 300)
        => SlideIn(el, distance, 0, ms);

    /// <summary>A05 从上方滑入</summary>
    public static void SlideInTop(FrameworkElement el, double distance = 36, double ms = 300)
        => SlideInY(el, -distance, ms);

    /// <summary>A06 从下方滑入</summary>
    public static void SlideInBottom(FrameworkElement el, double distance = 36, double ms = 300)
        => SlideInY(el, distance, ms);

    private static void SlideIn(FrameworkElement el, double fromX, double toX, double ms)
    {
        var t = Tr(el);
        t.X = toX;
        el.Opacity = 1;
        if (!Enabled) return;
        AnimTo(el, UIElement.OpacityProperty, 0, 1, ms);
        AnimTo(t, TranslateTransform.XProperty, fromX, toX, ms);
    }

    private static void SlideInY(FrameworkElement el, double fromY, double ms)
    {
        var t = Tr(el);
        t.Y = 0;
        el.Opacity = 1;
        if (!Enabled) return;
        AnimTo(el, UIElement.OpacityProperty, 0, 1, ms);
        AnimTo(t, TranslateTransform.YProperty, fromY, 0, ms);
    }

    /// <summary>A07 向左滑出</summary>
    public static void SlideOutLeft(FrameworkElement el, double distance = 48, double ms = 200)
    {
        var t = Tr(el);
        if (!Enabled) { t.X = -distance; el.Opacity = 0; return; }
        AnimTo(el, UIElement.OpacityProperty, 1, 0, ms, EaseIn);
        AnimTo(t, TranslateTransform.XProperty, 0, -distance, ms, EaseIn);
    }

    /// <summary>A08 向右滑出</summary>
    public static void SlideOutRight(FrameworkElement el, double distance = 48, double ms = 200)
    {
        var t = Tr(el);
        if (!Enabled) { t.X = distance; el.Opacity = 0; return; }
        AnimTo(el, UIElement.OpacityProperty, 1, 0, ms, EaseIn);
        AnimTo(t, TranslateTransform.XProperty, 0, distance, ms, EaseIn);
    }

    /// <summary>A09 弹入（缩放 0.86 → 1，带回弹）</summary>
    public static void PopIn(FrameworkElement el, double ms = 260)
    {
        var s = Sc(el);
        s.ScaleX = 1;
        s.ScaleY = 1;
        el.Opacity = 1;
        if (!Enabled) return;
        AnimTo(el, UIElement.OpacityProperty, 0, 1, ms * 0.7);
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 };
        AnimTo(s, ScaleTransform.ScaleXProperty, 0.86, 1, ms, ease);
        AnimTo(s, ScaleTransform.ScaleYProperty, 0.86, 1, ms, ease);
    }

    /// <summary>A10 弹退（收缩淡出）</summary>
    public static void PopOut(FrameworkElement el, double ms = 180)
    {
        var s = Sc(el);
        if (!Enabled) { el.Opacity = 0; s.ScaleX = 0.9; s.ScaleY = 0.9; return; }
        AnimTo(el, UIElement.OpacityProperty, 1, 0, ms, EaseIn);
        AnimTo(s, ScaleTransform.ScaleXProperty, 1, 0.88, ms, EaseIn);
        AnimTo(s, ScaleTransform.ScaleYProperty, 1, 0.88, ms, EaseIn);
    }

    /// <summary>A11 弹性落入（ElasticEase）</summary>
    public static void ElasticIn(FrameworkElement el, double ms = 620)
    {
        var s = Sc(el);
        s.ScaleX = 1;
        s.ScaleY = 1;
        el.Opacity = 1;
        if (!Enabled) return;
        var ease = new ElasticEase { EasingMode = EasingMode.EaseOut, Oscillations = 2, Springiness = 5 };
        AnimTo(el, UIElement.OpacityProperty, 0, 1, ms * 0.5);
        AnimTo(s, ScaleTransform.ScaleXProperty, 0.7, 1, ms, ease);
        AnimTo(s, ScaleTransform.ScaleYProperty, 0.7, 1, ms, ease);
    }

    /// <summary>A12 逐项淡入（列表错峰，每项延迟 index*40ms）</summary>
    public static void StaggerFadeIn(IEnumerable<FrameworkElement> items, double ms = 220, double stepMs = 40)
    {
        var i = 0;
        foreach (var item in items)
        {
            item.Opacity = 1;
            if (Enabled)
            {
                AnimTo(item, UIElement.OpacityProperty, 0, 1, ms, EaseOut, i * stepMs);
                var t = Tr(item);
                t.Y = 0;
                AnimTo(t, TranslateTransform.YProperty, 14, 0, ms, EaseOut, i * stepMs);
            }
            i++;
        }
    }

    /// <summary>A13 瀑布滑入（左侧偏移 + 淡入，逐项递增）</summary>
    public static void CascadeSlideIn(IEnumerable<FrameworkElement> items, double ms = 260, double stepMs = 45)
    {
        var i = 0;
        foreach (var item in items)
        {
            item.Opacity = 1;
            if (Enabled)
            {
                var t = Tr(item);
                t.X = 0;
                AnimTo(item, UIElement.OpacityProperty, 0, 1, ms, EaseOut, i * stepMs);
                AnimTo(t, TranslateTransform.XProperty, -32, 0, ms, EaseOut, i * stepMs);
            }
            i++;
        }
    }

    /// <summary>A14 纵向展开（高度从 0 到实测高度）</summary>
    public static void UnfoldVertical(FrameworkElement el, double ms = 260)
    {
        var target = double.IsNaN(el.Height) ? el.ActualHeight : el.Height;
        if (target <= 0) target = 120;
        el.Height = target;
        if (!Enabled) return;
        AnimTo(el, FrameworkElement.HeightProperty, 0, target, ms, EaseOut);
    }

    /// <summary>A15 纵向收起</summary>
    public static void CollapseVertical(FrameworkElement el, double ms = 220)
    {
        var from = double.IsNaN(el.Height) ? el.ActualHeight : el.Height;
        el.Height = 0;
        if (!Enabled) return;
        AnimTo(el, FrameworkElement.HeightProperty, from, 0, ms, EaseIn);
    }

    /// <summary>A16 横向展开（宽度从 0 到实测宽度）</summary>
    public static void GrowWidth(FrameworkElement el, double ms = 240)
    {
        var target = double.IsNaN(el.Width) ? el.ActualWidth : el.Width;
        if (target <= 0) target = 160;
        el.Width = target;
        if (!Enabled) return;
        AnimTo(el, FrameworkElement.WidthProperty, 0, target, ms, EaseOut);
    }

    /// <summary>A17 横向收缩</summary>
    public static void ShrinkWidth(FrameworkElement el, double ms = 200)
    {
        var from = double.IsNaN(el.Width) ? el.ActualWidth : el.Width;
        el.Width = 0;
        if (!Enabled) return;
        AnimTo(el, FrameworkElement.WidthProperty, from, 0, ms, EaseIn);
    }

    /// <summary>A18 纵向翻转进入（ScaleY 0 → 1）</summary>
    public static void FlipInX(FrameworkElement el, double ms = 300)
    {
        var s = Sc(el);
        s.ScaleY = 1;
        el.Opacity = 1;
        if (!Enabled) return;
        AnimTo(el, UIElement.OpacityProperty, 0, 1, ms * 0.8);
        AnimTo(s, ScaleTransform.ScaleYProperty, 0.05, 1, ms, EaseOut);
    }

    /// <summary>A19 横向翻转进入（ScaleX 0 → 1）</summary>
    public static void FlipInY(FrameworkElement el, double ms = 300)
    {
        var s = Sc(el);
        s.ScaleX = 1;
        el.Opacity = 1;
        if (!Enabled) return;
        AnimTo(el, UIElement.OpacityProperty, 0, 1, ms * 0.8);
        AnimTo(s, ScaleTransform.ScaleXProperty, 0.05, 1, ms, EaseOut);
    }

    /// <summary>A20 放大聚焦进入（0.9 → 1，快速淡入）</summary>
    public static void ZoomIn(FrameworkElement el, double ms = 200)
    {
        var s = Sc(el);
        s.ScaleX = 1;
        s.ScaleY = 1;
        el.Opacity = 1;
        if (!Enabled) return;
        AnimTo(el, UIElement.OpacityProperty, 0, 1, ms);
        AnimTo(s, ScaleTransform.ScaleXProperty, 0.9, 1, ms);
        AnimTo(s, ScaleTransform.ScaleYProperty, 0.9, 1, ms);
    }

    // ===================== A21–A34：交互反馈 =====================

    /// <summary>A21 悬停上浮（终态写入基值，动画结束后保持上浮，不会在鼠标未移开时弹回）</summary>
    public static void HoverLift(FrameworkElement el, double distance = 2)
    {
        var t = Tr(el);
        var from = t.Y;
        t.Y = -distance;
        if (!Enabled) return;
        AnimTo(t, TranslateTransform.YProperty, from, -distance, 160);
    }

    /// <summary>A22 悬停复位</summary>
    public static void HoverReset(FrameworkElement el)
    {
        var t = Tr(el);
        var from = t.Y;
        t.Y = 0;
        if (!Enabled) return;
        AnimTo(t, TranslateTransform.YProperty, from, 0, 180);
    }

    /// <summary>A23 按下缩小（终态写入基值，按住期间保持缩小）</summary>
    public static void PressDown(FrameworkElement el, double scale = 0.95)
    {
        var s = Sc(el);
        var fromX = s.ScaleX;
        var fromY = s.ScaleY;
        s.ScaleX = scale;
        s.ScaleY = scale;
        if (!Enabled) return;
        AnimTo(s, ScaleTransform.ScaleXProperty, fromX, scale, 90, EaseOut);
        AnimTo(s, ScaleTransform.ScaleYProperty, fromY, scale, 90, EaseOut);
    }

    /// <summary>A24 松开回弹（从当前缩放回弹到 1，带回弹缓动）</summary>
    public static void PressRelease(FrameworkElement el)
    {
        var s = Sc(el);
        var fromX = s.ScaleX;
        var fromY = s.ScaleY;
        s.ScaleX = 1;
        s.ScaleY = 1;
        if (!Enabled) return;
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 };
        AnimTo(s, ScaleTransform.ScaleXProperty, fromX, 1, 220, ease);
        AnimTo(s, ScaleTransform.ScaleYProperty, fromY, 1, 220, ease);
    }

    /// <summary>A57 水平轻推（快捷入口箭头、最近游玩行悬停右移，移开后回位）</summary>
    public static void NudgeX(FrameworkElement el, double toX, double ms = 160)
    {
        var t = Tr(el);
        var from = t.X;
        t.X = toX;
        if (!Enabled) return;
        AnimTo(t, TranslateTransform.XProperty, from, toX, ms);
    }

    /// <summary>A25 点击脉冲（一次放大回弹）</summary>
    public static void RippleScale(FrameworkElement el, double peak = 1.06, double ms = 320)
    {
        var s = Sc(el);
        s.ScaleX = 1;
        s.ScaleY = 1;
        if (!Enabled) return;
        var a = new DoubleAnimationUsingKeyFrames { Duration = new Duration(TimeSpan.FromMilliseconds(ms)) };
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        a.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(0)));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(peak, KeyTime.FromPercent(0.35), ease));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(1), ease));
        s.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        s.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }

    /// <summary>A26 水平抖动（错误提示）</summary>
    public static void ShakeHorizontal(FrameworkElement el, double amplitude = 8, double ms = 420)
    {
        var t = Tr(el);
        t.X = 0;
        if (!Enabled) return;
        var a = new DoubleAnimationUsingKeyFrames { Duration = new Duration(TimeSpan.FromMilliseconds(ms)) };
        for (var i = 0; i <= 6; i++)
        {
            var v = i % 2 == 0 ? amplitude : -amplitude;
            if (i == 6) v = 0;
            a.KeyFrames.Add(new LinearDoubleKeyFrame(v, KeyTime.FromPercent(i / 6.0)));
        }
        t.BeginAnimation(TranslateTransform.XProperty, a);
    }

    /// <summary>A27 垂直抖动</summary>
    public static void ShakeVertical(FrameworkElement el, double amplitude = 6, double ms = 380)
    {
        var t = Tr(el);
        t.Y = 0;
        if (!Enabled) return;
        var a = new DoubleAnimationUsingKeyFrames { Duration = new Duration(TimeSpan.FromMilliseconds(ms)) };
        for (var i = 0; i <= 5; i++)
        {
            var v = i % 2 == 0 ? amplitude : -amplitude;
            if (i == 5) v = 0;
            a.KeyFrames.Add(new LinearDoubleKeyFrame(v, KeyTime.FromPercent(i / 5.0)));
        }
        t.BeginAnimation(TranslateTransform.YProperty, a);
    }

    /// <summary>A28 呼吸脉冲（透明度循环）</summary>
    public static void PulseOpacity(FrameworkElement el, double min = 0.45, double ms = 900)
    {
        el.Opacity = 1;
        if (!Enabled) return;
        Loop(el, UIElement.OpacityProperty, 1, min, ms);
    }

    /// <summary>A29 心跳缩放（循环）</summary>
    public static void Heartbeat(FrameworkElement el, double peak = 1.06, double ms = 800)
    {
        var s = Sc(el);
        s.ScaleX = 1;
        s.ScaleY = 1;
        if (!Enabled) return;
        var a = new DoubleAnimationUsingKeyFrames { Duration = new Duration(TimeSpan.FromMilliseconds(ms)), RepeatBehavior = RepeatBehavior.Forever };
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseInOut };
        a.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(0)));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(peak, KeyTime.FromPercent(0.2), ease));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(0.4), ease));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(1)));
        s.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        s.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }

    /// <summary>A30 旋转一周（图标刷新）</summary>
    public static void SpinOnce(FrameworkElement el, double ms = 520)
    {
        var r = Ro(el);
        r.Angle = 0;
        if (!Enabled) return;
        AnimTo(r, RotateTransform.AngleProperty, 0, 360, ms, EaseInOut);
    }

    /// <summary>A31 持续旋转（加载图标）</summary>
    public static void SpinLoop(FrameworkElement el, double ms = 1100)
    {
        var r = Ro(el);
        if (!Enabled) { r.Angle = 0; return; }
        Loop(r, RotateTransform.AngleProperty, 0, 360, ms, autoReverse: false);
    }

    /// <summary>A32 左右摇摆（钟摆）</summary>
    public static void Wobble(FrameworkElement el, double angle = 7, double ms = 700)
    {
        var r = Ro(el);
        r.Angle = 0;
        if (!Enabled) return;
        Loop(r, RotateTransform.AngleProperty, -angle, angle, ms);
    }

    /// <summary>A33 果冻挤压（先横向拉伸再回弹）</summary>
    public static void JellySquash(FrameworkElement el, double ms = 420)
    {
        var s = Sc(el);
        s.ScaleX = 1;
        s.ScaleY = 1;
        if (!Enabled) return;
        var sx = new DoubleAnimationUsingKeyFrames { Duration = new Duration(TimeSpan.FromMilliseconds(ms)) };
        var ease = new ElasticEase { EasingMode = EasingMode.EaseOut, Oscillations = 1, Springiness = 6 };
        sx.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(0)));
        sx.KeyFrames.Add(new EasingDoubleKeyFrame(1.12, KeyTime.FromPercent(0.3), ease));
        sx.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(1), ease));
        var sy = new DoubleAnimationUsingKeyFrames { Duration = new Duration(TimeSpan.FromMilliseconds(ms)) };
        sy.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(0)));
        sy.KeyFrames.Add(new EasingDoubleKeyFrame(0.9, KeyTime.FromPercent(0.3), ease));
        sy.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(1), ease));
        s.BeginAnimation(ScaleTransform.ScaleXProperty, sx);
        s.BeginAnimation(ScaleTransform.ScaleYProperty, sy);
    }

    /// <summary>A34 上跳（一次）</summary>
    public static void JumpUp(FrameworkElement el, double height = 10, double ms = 340)
    {
        var t = Tr(el);
        t.Y = 0;
        if (!Enabled) return;
        var a = new DoubleAnimationUsingKeyFrames { Duration = new Duration(TimeSpan.FromMilliseconds(ms)) };
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        a.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0)));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(-height, KeyTime.FromPercent(0.4), ease));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1), ease));
        t.BeginAnimation(TranslateTransform.YProperty, a);
    }

    // ===================== A35–A46：光效与氛围 =====================

    /// <summary>A35 阴影光晕脉冲（循环）</summary>
    public static void GlowPulse(FrameworkElement el, Color color, double ms = 1600)
    {
        if (el.Effect is not DropShadowEffect fx)
        {
            fx = new DropShadowEffect { Color = color, BlurRadius = 22, ShadowDepth = 0, Opacity = 0.25, Direction = 270 };
            el.Effect = fx;
        }
        if (!Enabled) return;
        fx.Color = color;
        Loop(fx, DropShadowEffect.OpacityProperty, 0.15, 0.45, ms);
    }

    /// <summary>A36 亮度闪烁（快速两次，提示成功）</summary>
    public static void BlinkSuccess(FrameworkElement el, double ms = 500)
    {
        el.Opacity = 1;
        if (!Enabled) return;
        var a = new DoubleAnimationUsingKeyFrames { Duration = new Duration(TimeSpan.FromMilliseconds(ms)) };
        a.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(0)));
        a.KeyFrames.Add(new LinearDoubleKeyFrame(0.35, KeyTime.FromPercent(0.25)));
        a.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(0.5)));
        a.KeyFrames.Add(new LinearDoubleKeyFrame(0.5, KeyTime.FromPercent(0.75)));
        a.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(1)));
        el.BeginAnimation(UIElement.OpacityProperty, a);
    }

    /// <summary>A37 水平扫光（高光条从左掠到右，循环）</summary>
    public static void SweepHighlight(FrameworkElement el, double distance = 260, double ms = 1800)
    {
        var t = Tr(el);
        if (!Enabled) { t.X = 0; return; }
        t.X = -distance;
        var a = new DoubleAnimation(-distance, distance, new Duration(TimeSpan.FromMilliseconds(ms)))
        {
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = EaseInOut
        };
        t.BeginAnimation(TranslateTransform.XProperty, a);
    }

    /// <summary>A38 微光闪烁（透明度抖动循环，模拟玻璃反光）</summary>
    public static void Shimmer(FrameworkElement el, double ms = 2400)
    {
        el.Opacity = 1;
        if (!Enabled) return;
        var a = new DoubleAnimationUsingKeyFrames { Duration = new Duration(TimeSpan.FromMilliseconds(ms)), RepeatBehavior = RepeatBehavior.Forever };
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseInOut };
        a.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(0)));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(0.72, KeyTime.FromPercent(0.35), ease));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(0.7), ease));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(1)));
        el.BeginAnimation(UIElement.OpacityProperty, a);
    }

    /// <summary>A39 缓慢漂浮（垂直循环，用于背景气泡）</summary>
    public static void FloatingLoop(FrameworkElement el, double distance = 14, double ms = 5200, double delayMs = 0)
    {
        var t = Tr(el);
        t.Y = 0;
        if (!Enabled) return;
        var a = new DoubleAnimation(0, -distance, new Duration(TimeSpan.FromMilliseconds(ms)))
        {
            RepeatBehavior = RepeatBehavior.Forever,
            AutoReverse = true,
            EasingFunction = EaseInOut,
            BeginTime = TimeSpan.FromMilliseconds(delayMs)
        };
        t.BeginAnimation(TranslateTransform.YProperty, a);
    }

    /// <summary>A40 横向漂移（水平循环，用于背景气泡）</summary>
    public static void DriftX(FrameworkElement el, double distance = 26, double ms = 6400, double delayMs = 0)
    {
        var t = Tr(el);
        t.X = 0;
        if (!Enabled) return;
        var a = new DoubleAnimation(0, distance, new Duration(TimeSpan.FromMilliseconds(ms)))
        {
            RepeatBehavior = RepeatBehavior.Forever,
            AutoReverse = true,
            EasingFunction = EaseInOut,
            BeginTime = TimeSpan.FromMilliseconds(delayMs)
        };
        t.BeginAnimation(TranslateTransform.XProperty, a);
    }

    /// <summary>A41 呼吸缩放（循环，用于强调块）</summary>
    public static void BreathingScale(FrameworkElement el, double min = 0.98, double ms = 3400)
    {
        var s = Sc(el);
        s.ScaleX = 1;
        s.ScaleY = 1;
        if (!Enabled) return;
        Loop(s, ScaleTransform.ScaleXProperty, min, 1, ms);
        Loop(s, ScaleTransform.ScaleYProperty, min, 1, ms);
    }

    /// <summary>A42 跑马灯（水平循环位移）</summary>
    public static void Marquee(FrameworkElement el, double distance = 220, double ms = 6000)
    {
        var t = Tr(el);
        if (!Enabled) { t.X = 0; return; }
        t.X = 0;
        var a = new DoubleAnimation(0, -distance, new Duration(TimeSpan.FromMilliseconds(ms)))
        {
            RepeatBehavior = RepeatBehavior.Forever
        };
        t.BeginAnimation(TranslateTransform.XProperty, a);
    }

    /// <summary>A43 呼吸透明度（极慢，用于背景光斑）</summary>
    public static void Breathe(FrameworkElement el, double min = 0.55, double ms = 7000)
    {
        el.Opacity = 1;
        if (!Enabled) return;
        Loop(el, UIElement.OpacityProperty, 1, min, ms);
    }

    /// <summary>A44 拖尾淡出（快速衰减，用于点击涟漪残留）</summary>
    public static void TrailFade(FrameworkElement el, double ms = 700)
    {
        el.Opacity = 0;
        if (!Enabled) return;
        AnimTo(el, UIElement.OpacityProperty, 0.55, 0, ms, EaseOut);
    }

    /// <summary>A45 光晕扩张（阴影半径增大）</summary>
    public static void GlowExpand(FrameworkElement el, Color color, double ms = 420)
    {
        if (el.Effect is not DropShadowEffect fx)
        {
            fx = new DropShadowEffect { Color = color, BlurRadius = 6, ShadowDepth = 0, Opacity = 0.5, Direction = 270 };
            el.Effect = fx;
        }
        fx.Color = color;
        fx.Opacity = 0.5;
        if (!Enabled) return;
        AnimTo(fx, DropShadowEffect.BlurRadiusProperty, 6, 28, ms, EaseOut);
    }

    /// <summary>A46 强调色闪动（文字提示）</summary>
    public static void AccentFlash(FrameworkElement el, double ms = 620)
    {
        el.Opacity = 1;
        if (!Enabled) return;
        var a = new DoubleAnimationUsingKeyFrames { Duration = new Duration(TimeSpan.FromMilliseconds(ms)) };
        a.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(0)));
        a.KeyFrames.Add(new LinearDoubleKeyFrame(0.4, KeyTime.FromPercent(0.3)));
        a.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(0.6)));
        a.KeyFrames.Add(new LinearDoubleKeyFrame(0.6, KeyTime.FromPercent(0.8)));
        a.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(1)));
        el.BeginAnimation(UIElement.OpacityProperty, a);
    }

    // ===================== A47–A56：页面与容器过渡 =====================

    /// <summary>A47 页面切换（方向感知的淡入 + 平移 + 轻微缩放）</summary>
    public static void PageTransition(FrameworkElement page, int direction, double ms = 280)
    {
        page.Opacity = 1;
        if (!Enabled) return;
        var t = page.RenderTransform as TranslateTransform;
        if (t is null)
        {
            t = new TranslateTransform();
            page.RenderTransform = t;
        }
        t.X = 0;
        AnimTo(page, UIElement.OpacityProperty, 0, 1, ms * 0.75);
        AnimTo(t, TranslateTransform.XProperty, 52 * direction, 0, ms);
    }

    /// <summary>
    /// 页面退场（与 PageTransition 配对使用）：旧页朝“行进反方向”滑出并淡出，
    /// 动画结束后折叠。direction 语义同 PageTransition：+1 表示向前进（旧页向左滑出），
    /// -1 表示向后退（旧页向右滑出），保证左右切换都连贯。
    /// </summary>
    public static void PageExit(FrameworkElement page, int direction, double ms = 220)
    {
        if (!Enabled) { page.Visibility = Visibility.Collapsed; return; }
        var t = page.RenderTransform as TranslateTransform;
        if (t is null) { t = new TranslateTransform(); page.RenderTransform = t; }
        // 取消该页可能仍在进行的入场/退场动画，避免状态叠加
        t.BeginAnimation(TranslateTransform.XProperty, null);
        page.BeginAnimation(UIElement.OpacityProperty, null);
        t.X = 0;
        page.Opacity = 1;

        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        t.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(0, -52 * direction, TimeSpan.FromMilliseconds(ms))
            { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(ms))
        { EasingFunction = ease, FillBehavior = FillBehavior.Stop };
        fade.Completed += (_, _) =>
        {
            // 自然结束才折叠；若中途被新的 ShowPage 清掉动画，这里不会触发
            page.Visibility = Visibility.Collapsed;
            page.Opacity = 1;
            t.X = 0;
        };
        page.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    /// <summary>A48 内容区入场（自上而下淡入，界面首次显示）</summary>
    public static void ContentEnter(FrameworkElement el, double ms = 420)
    {
        el.Opacity = 1;
        if (!Enabled) return;
        var t = Tr(el);
        t.Y = 0;
        AnimTo(el, UIElement.OpacityProperty, 0, 1, ms);
        AnimTo(t, TranslateTransform.YProperty, 18, 0, ms);
    }

    /// <summary>A49 模态遮罩淡入</summary>
    public static void OverlayFadeIn(FrameworkElement el, double ms = 200)
    {
        el.Opacity = 0.001;
        if (!Enabled) { el.Opacity = 1; return; }
        AnimTo(el, UIElement.OpacityProperty, 0, 1, ms);
    }

    /// <summary>A50 模态遮罩淡出</summary>
    public static void OverlayFadeOut(FrameworkElement el, double ms = 180)
    {
        el.Opacity = 1;
        if (!Enabled) { el.Opacity = 0; return; }
        AnimTo(el, UIElement.OpacityProperty, 1, 0, ms, EaseIn);
    }

    /// <summary>A51 对话框缩放入场</summary>
    public static void DialogEnter(FrameworkElement el, double ms = 260)
    {
        var s = Sc(el);
        s.ScaleX = 1;
        s.ScaleY = 1;
        el.Opacity = 1;
        if (!Enabled) return;
        AnimTo(el, UIElement.OpacityProperty, 0, 1, ms * 0.8);
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 };
        AnimTo(s, ScaleTransform.ScaleXProperty, 0.92, 1, ms, ease);
        AnimTo(s, ScaleTransform.ScaleYProperty, 0.92, 1, ms, ease);
    }

    /// <summary>A52 指示器滑动（导航胶囊跟随）</summary>
    public static void IndicatorSlide(TranslateTransform transform, double toX, double ms = 260)
    {
        if (!Enabled) { transform.X = toX; return; }
        AnimTo(transform, TranslateTransform.XProperty, transform.X, toX, ms);
    }

    /// <summary>A53 指示器纵向滑动（设置页标签）</summary>
    public static void IndicatorSlideY(TranslateTransform transform, double toY, double ms = 240)
    {
        if (!Enabled) { transform.Y = toY; return; }
        AnimTo(transform, TranslateTransform.YProperty, transform.Y, toY, ms);
    }

    /// <summary>A54 宽度自适应过渡（胶囊宽度变化）</summary>
    public static void WidthTo(FrameworkElement el, double toWidth, double ms = 240)
    {
        var from = el.ActualWidth;
        if (from <= 0) from = toWidth;
        el.Width = toWidth;
        if (!Enabled) return;
        AnimTo(el, FrameworkElement.WidthProperty, from, toWidth, ms, EaseOut);
    }

    /// <summary>A55 滚动到顶部（平滑）</summary>
    public static void ScrollToTop(ScrollViewer? viewer, double ms = 340)
    {
        if (viewer is null) return;
        var from = viewer.VerticalOffset;
        if (!Enabled || from <= 0) { viewer.ScrollToVerticalOffset(0); return; }
        var a = new DoubleAnimation(from, 0, new Duration(TimeSpan.FromMilliseconds(ms))) { EasingFunction = EaseOut };
        var helper = new ScrollOffsetAnimator(viewer);
        a.Completed += (_, _) => helper.Detach();
        viewer.ScrollToVerticalOffset(from);
        helper.Animate(a);
    }

    /// <summary>A56 状态文字切换（淡出→切换文本→淡入由调用方配合使用）</summary>
    public static void StatusSwap(FrameworkElement el, Action swap, double ms = 150)
    {
        if (!Enabled) { swap(); return; }
        el.Opacity = 1;
        var a = new DoubleAnimation(1, 0.15, new Duration(TimeSpan.FromMilliseconds(ms)))
        {
            EasingFunction = EaseIn,
            FillBehavior = FillBehavior.HoldEnd
        };
        a.Completed += (_, _) =>
        {
            swap();
            AnimTo(el, UIElement.OpacityProperty, 0.15, 1, ms * 1.6);
        };
        el.BeginAnimation(UIElement.OpacityProperty, a);
    }

    /// <summary>ScrollViewer 偏移量动画辅助：WPF 的 VerticalOffset 只读，需借助附加属性桥接。</summary>
    private sealed class ScrollOffsetAnimator
    {
        private readonly ScrollViewer _viewer;
        private static readonly DependencyProperty OffsetProperty =
            DependencyProperty.RegisterAttached("Offset", typeof(double), typeof(ScrollOffsetAnimator),
                new PropertyMetadata(0.0, OnOffsetChanged));

        public ScrollOffsetAnimator(ScrollViewer viewer) => _viewer = viewer;

        private static void OnOffsetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is ScrollViewer sv && e.NewValue is double v)
                sv.ScrollToVerticalOffset(v);
        }

        public void Animate(DoubleAnimation animation)
        {
            _viewer.SetValue(OffsetProperty, 0.0);
            _viewer.BeginAnimation(OffsetProperty, animation);
        }

        public void Detach()
        {
            _viewer.BeginAnimation(OffsetProperty, null);
            _viewer.SetValue(OffsetProperty, 0.0);
        }
    }
}
