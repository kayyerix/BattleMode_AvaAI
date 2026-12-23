using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace BattleMode.Views;

/// <summary>HUD shapes and motion, inspired by the assembling frames of Arwes. Animates transforms and opacity only.</summary>
internal static class Hud
{
    private static readonly IEasingFunction Ease = new CubicEase { EasingMode = EasingMode.EaseOut };
    private static SolidColorBrush B(string hex) => new((Color)ColorConverter.ConvertFromString(hex));

    private static DoubleAnimation To(double from, double to, double ms, double delay) => new(from, to, TimeSpan.FromMilliseconds(ms))
        { BeginTime = TimeSpan.FromMilliseconds(delay), EasingFunction = Ease, FillBehavior = FillBehavior.HoldEnd };

    /// <summary>Cut-corner panel: opens from a thin line, then corner accents and content come in.</summary>
    public static FrameworkElement Frame(UIElement content, double delay, bool reveal = true)
    {
        var shape = new Path { Fill = B("#EB0B1218"), Stroke = B("#445EE6D0"), StrokeThickness = 1 };
        var accent = new Path { Stroke = B("#5EE6D0"), StrokeThickness = 2.5 };
        var body = new Border { Child = content, Padding = new Thickness(18), Opacity = 0 };
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 12), Opacity = 0 };
        grid.Children.Add(shape); grid.Children.Add(accent); grid.Children.Add(body);
        grid.SizeChanged += (_, e) =>
        {
            double w = e.NewSize.Width - 2, h = e.NewSize.Height - 2;
            if (w < 40 || h < 40) return;
            shape.Data = Geometry.Parse(FormattableString.Invariant($"M18,1 L{w},1 L{w},{h - 18} L{w - 18},{h} L1,{h} L1,18 Z"));
            accent.Data = Geometry.Parse(FormattableString.Invariant($"M1,44 L1,18 L18,1 L72,1 M{w},{h - 44} L{w},{h - 18} L{w - 18},{h} L{w - 72},{h}"));
        };
        var scale = new ScaleTransform(1, reveal ? .02 : 1);
        if (!reveal) { grid.Opacity = 1; body.Opacity = 1; }
        grid.RenderTransform = scale;
        grid.RenderTransformOrigin = new Point(.5, .5);
        grid.Loaded += (_, _) =>
        {
            if (reveal)
            {
                grid.BeginAnimation(UIElement.OpacityProperty, To(0, 1, 120, delay));
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, To(.02, 1, 420, delay + 80));
                body.BeginAnimation(UIElement.OpacityProperty, To(0, 1, 300, delay + 380));
            }
            var glow = new DoubleAnimation(1, .35, TimeSpan.FromSeconds(2.4)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
            Timeline.SetDesiredFrameRate(glow, 20);
            accent.BeginAnimation(UIElement.OpacityProperty, glow);
        };
        return grid;
    }

    /// <summary>Two counter-rotating dashed rings around a glowing core.</summary>
    public static FrameworkElement Core(double size)
    {
        var grid = new Grid { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Right };
        void Ring(double d, string color, double dash, double seconds, int direction)
        {
            var spin = new RotateTransform();
            grid.Children.Add(new Ellipse { Width = d, Height = d, Stroke = B(color), StrokeThickness = 2,
                StrokeDashArray = new DoubleCollection { dash, 3 }, RenderTransform = spin, RenderTransformOrigin = new Point(.5, .5) });
            var turning = new DoubleAnimation(0, 360 * direction, TimeSpan.FromSeconds(seconds)) { RepeatBehavior = RepeatBehavior.Forever };
            Timeline.SetDesiredFrameRate(turning, 30);
            spin.BeginAnimation(RotateTransform.AngleProperty, turning);
        }
        Ring(size, "#5EE6D0", 8, 9, 1);
        Ring(size * .68, "#5AA9FF", 3, 6, -1);
        grid.Children.Add(new Ellipse { Width = size * .3, Height = size * .3,
            Fill = new RadialGradientBrush(Colors.White, Color.FromArgb(0, 94, 230, 208)) });
        return grid;
    }
}
