using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using ShiningGlowCraftLauncher.Services;

namespace ShiningGlowCraftLauncher;

/// <summary>
/// 像素风聊天气泡提示：
/// 1) 启动后头像上方提示可进入账号管理页，可点右上角像素叉关闭，约 12 秒后自动消失；
/// 2) 之后每 1 分钟在随机位置弹出一条随机提示气泡，可关闭，约 10 秒后自动消失。
/// </summary>
public partial class MainWindow
{
    // 锚点只存 key，展示时再查当前窗口的控件：静态数组持有控件引用会泄漏且二次开窗失效
    private static readonly (string Text, string? AnchorKey)[] RandomBubbleTips =
    {
        ("按 Ctrl+1 启动 · Ctrl+2 下载 · Ctrl+3 联机 · Ctrl+4 好友 · Ctrl+5 设置", null),
        ("点击左侧「下载」按钮，可搜索 Mod、整合包与光影", "download"),
        ("在主页右侧「最近游玩」点击条目，可快速切换版本", null),
        ("按 F5 可以刷新当前页面的列表", null),
        ("导入整合包会自动创建独立实例并补齐依赖", null),
        ("设置 → 下载设置 里可以开启 DoH 加密解析下载域名", null),
        ("设置 → 个性化 里可以切换浅色 / 深色外观，或改回顶部栏", null),
        ("点击侧边栏顶部的齿轮图标，进入设置页", "settings")
    };

    private readonly Random _bubbleRandom = new();
    private readonly Dictionary<FrameworkElement, DispatcherTimer> _bubbleTimers = new();
    private DispatcherTimer? _bubbleFirstTimer;
    private DispatcherTimer? _bubbleMinuteTimer;
    private bool _bubbleInitialized;

    private void InitBubbleHints()
    {
        if (_bubbleInitialized || BubbleLayer is null) return;
        _bubbleInitialized = true;

        // 启动动画结束后，在头像上方弹出引导气泡
        _bubbleFirstTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2400) };
        _bubbleFirstTimer.Tick += (_, _) =>
        {
            _bubbleFirstTimer?.Stop();
            ShowAvatarBubble();
        };
        _bubbleFirstTimer.Start();

        // 每 1 分钟随机位置弹出随机提示
        _bubbleMinuteTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _bubbleMinuteTimer.Tick += (_, _) => ShowRandomHintBubble();
        _bubbleMinuteTimer.Start();
    }

    private void StopBubbleHints()
    {
        _bubbleInitialized = false;
        _bubbleFirstTimer?.Stop();
        _bubbleFirstTimer = null;
        _bubbleMinuteTimer?.Stop();
        _bubbleMinuteTimer = null;
        foreach (var timer in _bubbleTimers.Values) timer.Stop();
        _bubbleTimers.Clear();
        BubbleLayer?.Children.Clear();
    }

    private FrameworkElement? FindBubble(string kind) =>
        BubbleLayer?.Children.OfType<FrameworkElement>().FirstOrDefault(c => (c.Tag as string) == kind);

    // ===================== 头像上方引导气泡 =====================

    private void ShowAvatarBubble()
    {
        if (BubbleLayer is null || AvatarHost is null || !IsLoaded) return;
        if (Page_Launch.Visibility != Visibility.Visible) return;

        DismissBubble(FindBubble("avatar"));

        const double width = 250;
        var bubble = BuildPixelBubble("点击侧边栏顶部的头像，添加或切换游戏账号", "avatar", width, 12, () => ShowPage(Page_Accounts));
        bubble.Measure(new Size(width, double.MaxValue));
        var size = bubble.DesiredSize;

        BubbleLayer.UpdateLayout();
        var layerW = BubbleLayer.ActualWidth > 0 ? BubbleLayer.ActualWidth : ActualWidth;
        var avatarPos = AvatarHost.TranslatePoint(new Point(0, 0), BubbleLayer);
        var avatarCenterX = avatarPos.X + AvatarHost.ActualWidth / 2;

        var left = Math.Clamp(avatarCenterX - width / 2, 14, Math.Max(14, layerW - width - 14));
        var top = avatarPos.Y - size.Height - 8;
        // 上方空间不足时改到下方显示
        if (top < 70) top = avatarPos.Y + AvatarHost.ActualHeight + 14;

        AttachBubble(bubble, left, top);
        // 尾巴对准头像中心
        var tail = bubble.Children.OfType<Canvas>().FirstOrDefault();
        if (tail != null)
        {
            var tailOffset = Math.Clamp(avatarCenterX - left, 26, width - 26);
            tail.Margin = new Thickness(tailOffset - 10, -1, 0, 0);
        }
    }

    // ===================== 每分钟随机位置提示 =====================

    private void ShowRandomHintBubble()
    {
        if (BubbleLayer is null || !IsLoaded) return;

        // 按 key 解析出当前窗口的锚点控件（不写回静态数组，避免跨窗口引用）
        var tip = RandomBubbleTips[_bubbleRandom.Next(RandomBubbleTips.Length)];
        FrameworkElement? anchor = tip.AnchorKey switch
        {
            "download" => BtnNavDownload,
            "settings" => BtnNavSettings,
            _ => null
        };
        const double width = 250;
        // 提示气泡默认不可点击（描述性）；只有贴到按钮旁时点击才跳到该页
        Action? hintClick = anchor switch
        {
            { } a when ReferenceEquals(a, BtnNavDownload) => () => Nav_Download_Click(a, new RoutedEventArgs()),
            { } a when ReferenceEquals(a, BtnNavSettings) => () => Nav_Settings_Click(a, new RoutedEventArgs()),
            _ => null
        };
        // 同一时间只保留一条随机提示，避免堆叠
        foreach (var old in BubbleLayer.Children.OfType<FrameworkElement>()
                     .Where(c => (c.Tag as string) == "hint").ToArray())
            DismissBubble(old);
        var bubble = BuildPixelBubble(tip.Text, "hint", width, 10, hintClick);
        bubble.Measure(new Size(width, double.MaxValue));
        var size = bubble.DesiredSize;

        BubbleLayer.UpdateLayout();
        var layerW = BubbleLayer.ActualWidth > 0 ? BubbleLayer.ActualWidth : ActualWidth;
        var layerH = BubbleLayer.ActualHeight > 0 ? BubbleLayer.ActualHeight : ActualHeight;

        double left, top;
        // 每条提示优先贴到它描述的控件旁（尾巴对准目标），避免“乱指”
        if (ReferenceEquals(anchor, BtnNavDownload) && BtnNavDownload.Visibility == Visibility.Visible)
        {
            var p = BtnNavDownload.TranslatePoint(new Point(0, 0), BubbleLayer);
            left = Math.Clamp(p.X - width + BtnNavDownload.ActualWidth / 2 + 20, 14, Math.Max(14, layerW - width - 14));
            top = Math.Max(70, p.Y - size.Height - 8);
            AttachBubble(bubble, left, top);
            return;
        }
        if (ReferenceEquals(anchor, BtnNavSettings) && BtnNavSettings.Visibility == Visibility.Visible)
        {
            var p = BtnNavSettings.TranslatePoint(new Point(0, 0), BubbleLayer);
            left = Math.Clamp(p.X - width + BtnNavSettings.ActualWidth / 2 + 20, 14, Math.Max(14, layerW - width - 14));
            top = Math.Max(70, p.Y - size.Height - 8);
            AttachBubble(bubble, left, top);
            return;
        }

        // 其余提示落在随机安全区，避开头像气泡
        Rect? avoid = null;
        var avatarBubble = FindBubble("avatar");
        if (avatarBubble != null && BubbleLayer.Children.Contains(avatarBubble))
        {
            var al = Canvas.GetLeft(avatarBubble);
            var at = Canvas.GetTop(avatarBubble);
            if (!double.IsNaN(al) && !double.IsNaN(at))
                avoid = new Rect(al - 8, at - 8, avatarBubble.DesiredSize.Width + 16, avatarBubble.DesiredSize.Height + 16);
        }

        left = 40; top = 120;
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var maxLeft = Math.Max(24, layerW - width - 24);
            var maxTop = Math.Max(84, layerH - size.Height - 90);
            left = 24 + _bubbleRandom.NextDouble() * Math.Max(1, maxLeft - 24);
            top = 84 + _bubbleRandom.NextDouble() * Math.Max(1, maxTop - 84);
            if (avoid == null || !new Rect(left - 8, top - 8, width + 16, size.Height + 16).IntersectsWith(avoid.Value))
                break;
        }

        AttachBubble(bubble, left, top);
    }

    private void AttachBubble(FrameworkElement bubble, double left, double top)
    {
        Canvas.SetLeft(bubble, left);
        Canvas.SetTop(bubble, top);
        BubbleLayer.Children.Add(bubble);
        if (!UiAnimations.Enabled) return;

        // 像素风弹出：直接到位 + 轻微放大
        bubble.Opacity = 0;
        bubble.RenderTransformOrigin = new Point(0.5, 1);
        var scale = new ScaleTransform(0.88, 0.88);
        bubble.RenderTransform = scale;
        var ease = new System.Windows.Media.Animation.BackEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut, Amplitude = 0.3 };
        bubble.BeginAnimation(UIElement.OpacityProperty,
            new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new System.Windows.Media.Animation.DoubleAnimation(0.88, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new System.Windows.Media.Animation.DoubleAnimation(0.88, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
    }

    private void DismissBubble(FrameworkElement? bubble)
    {
        if (bubble is null || BubbleLayer is null) return;
        if (_bubbleTimers.TryGetValue(bubble, out var timer))
        {
            timer.Stop();
            _bubbleTimers.Remove(bubble);
        }
        if (!BubbleLayer.Children.Contains(bubble)) return;

        if (!UiAnimations.Enabled)
        {
            BubbleLayer.Children.Remove(bubble);
            return;
        }
        var fade = new System.Windows.Media.Animation.DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(130))
        {
            FillBehavior = System.Windows.Media.Animation.FillBehavior.HoldEnd
        };
        fade.Completed += (_, _) => BubbleLayer.Children.Remove(bubble);
        bubble.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    // ===================== 像素风气泡构建 =====================

    /// <summary>构建 Minecraft 聊天框风格的像素气泡：纯黑描边 + 深色底 + 白色带硬阴影文字 + 像素叉 + 阶梯尾巴。</summary>
    private StackPanel BuildPixelBubble(string text, string kind, double width, int autoCloseSeconds, Action? onClick)
    {
        var root = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Width = width,
            Tag = kind,
            SnapsToDevicePixels = true
        };
        root.Effect = new DropShadowEffect
        {
            Color = Colors.Black,
            BlurRadius = 8,
            ShadowDepth = 2,
            Direction = 270,
            Opacity = 0.4,
            RenderingBias = RenderingBias.Performance
        };

        var boxHost = new Grid();
        var box = new Border
        {
            Background = FrozenBrush("#FF181818"),
            BorderBrush = Brushes.Black,
            BorderThickness = new Thickness(2),
            Padding = new Thickness(12, 9, 12, 9),
            Cursor = onClick != null ? Cursors.Hand : Cursors.Arrow,
            SnapsToDevicePixels = true,
            ToolTip = onClick != null ? "点击执行该提示对应的操作" : null
        };

        var message = new TextBlock
        {
            Text = text,
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = FrozenBrush("#FFF4F4F4"),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 20,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            SnapsToDevicePixels = true
        };
        TextOptions.SetTextFormattingMode(message, TextFormattingMode.Display);
        // Minecraft 风格的文字硬阴影：右下 1.5px 纯黑
        message.Effect = new DropShadowEffect
        {
            Color = Colors.Black,
            ShadowDepth = 1.5,
            Direction = 315,
            BlurRadius = 0,
            Opacity = 1,
            RenderingBias = RenderingBias.Performance
        };
        box.Child = message;
        boxHost.Children.Add(box);

        // 右上角像素叉
        var close = CreatePixelCloseButton(() => DismissBubble(root));
        boxHost.Children.Add(close);
        root.Children.Add(boxHost);

        // 阶梯状像素尾巴（朝下）
        root.Children.Add(CreatePixelTail(16));

        if (onClick != null)
        {
            box.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                DismissBubble(root);
                onClick();
            };
        }

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(autoCloseSeconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            DismissBubble(root);
        };
        timer.Start();
        _bubbleTimers[root] = timer;
        return root;
    }

    private static Border CreatePixelCloseButton(Action onClose)
    {
        var xMark = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 0,0 L 8,8 M 8,0 L 0,8"),
            Stroke = FrozenBrush("#FFF2F2F2"),
            StrokeThickness = 2.2,
            Width = 8,
            Height = 8,
            Stretch = Stretch.None,
            SnapsToDevicePixels = true,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var close = new Border
        {
            Width = 18,
            Height = 18,
            Background = FrozenBrush("#FF1B1B1B"),
            BorderBrush = Brushes.Black,
            BorderThickness = new Thickness(2),
            Cursor = Cursors.Hand,
            ToolTip = "关闭",
            SnapsToDevicePixels = true,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -8, -8, 0),
            Child = xMark
        };
        close.MouseEnter += (_, _) => close.Background = FrozenBrush("#FFB03030");
        close.MouseLeave += (_, _) => close.Background = FrozenBrush("#FF1B1B1B");
        close.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            onClose();
        };
        return close;
    }

    private static Canvas CreatePixelTail(double offset)
    {
        var canvas = new Canvas
        {
            Width = 20,
            Height = 12,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(offset - 10, -1, 0, 0),
            SnapsToDevicePixels = true
        };
        void R(double x, double y, double w, double h, Brush b)
        {
            var r = new System.Windows.Shapes.Rectangle { Width = w, Height = h, Fill = b };
            Canvas.SetLeft(r, x);
            Canvas.SetTop(r, y);
            canvas.Children.Add(r);
        }
        var fill = FrozenBrush("#FF181818");
        // 黑色像素轮廓
        R(0, 0, 20, 4, Brushes.Black);
        R(4, 4, 12, 4, Brushes.Black);
        R(8, 8, 4, 4, Brushes.Black);
        // 内部填充
        R(2, 0, 16, 4, fill);
        R(6, 4, 8, 4, fill);
        R(9, 8, 2, 4, fill);
        return canvas;
    }

    private static SolidColorBrush FrozenBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
