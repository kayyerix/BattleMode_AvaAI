using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace BattleMode.Views;

/// <summary>Bahasa desain bersama: kaca gelap membulat, cincin berputar, dan gerak masuk / keluar.</summary>
internal static class Hud
{
    public static SolidColorBrush B(string hex) => new((Color)ColorConverter.ConvertFromString(hex));

    public static Brush Glass() => new RadialGradientBrush
    {
        Center = new Point(.5, .2), GradientOrigin = new Point(.5, .2), RadiusX = .9, RadiusY = .9,
        GradientStops = { new GradientStop(Color.FromArgb(0xF5, 0x12, 0x30, 0x3A), 0), new GradientStop(Color.FromArgb(0xF5, 0x0B, 0x12, 0x18), 1) }
    };

    public static Border Panel(UIElement content) => new()
    {
        Child = content, Padding = new Thickness(20, 16, 20, 18), CornerRadius = new CornerRadius(28),
        Background = Glass(), BorderBrush = B("#445EE6D0"), BorderThickness = new Thickness(1)
    };

    /// <summary>Cincin luar samar dan dua cincin putus-putus yang berputar berlawanan, dengan isi di tengah.</summary>
    public static Grid Orbit(double size, UIElement? center = null)
    {
        var grid = new Grid { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center };
        grid.Children.Add(new Ellipse { Stroke = B("#225EE6D0"), StrokeThickness = 2 });
        grid.Children.Add(Spinner(size * .07, "#665EE6D0", new DoubleCollection { 24, 12, 4, 12 }, 14, 1));
        grid.Children.Add(Spinner(size * .14, "#335AA9FF", new DoubleCollection { 2, 8 }, 22, -1));
        if (center != null) grid.Children.Add(center);
        return grid;
    }

    public static Ellipse Spinner(double inset, string color, DoubleCollection dash, double seconds, int direction)
    {
        var spin = new RotateTransform();
        var ring = new Ellipse { Margin = new Thickness(inset), Stroke = B(color), StrokeThickness = 1.5, StrokeDashArray = dash,
            RenderTransform = spin, RenderTransformOrigin = new Point(.5, .5) };
        var turn = new DoubleAnimation(0, 360 * direction, TimeSpan.FromSeconds(seconds)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(turn, 30);
        spin.BeginAnimation(RotateTransform.AngleProperty, turn);
        return ring;
    }

    /// <summary>Busur searah jarum jam dari jam 12; fraction 0..1.</summary>
    public static Geometry Arc(double center, double radius, double fraction)
    {
        double a = Math.Clamp(fraction, 0, 0.999) * 2 * Math.PI;
        var figure = new PathFigure { StartPoint = new Point(center, center - radius) };
        figure.Segments.Add(new ArcSegment(new Point(center + radius * Math.Sin(a), center - radius * Math.Cos(a)),
            new Size(radius, radius), 0, a > Math.PI, SweepDirection.Clockwise, true));
        return new PathGeometry(new[] { figure });
    }

    /// <summary>Pengali durasi semua transisi: lebih besar = lebih lambat.</summary>
    public const double Pace = 1.6;
    public static int Ms(double ms) => (int)(ms * Pace);
    public static TimeSpan Span(double ms) => TimeSpan.FromMilliseconds(ms * Pace);

    public static DoubleAnimation Anim(double to, double ms, double delay = 0, IEasingFunction? ease = null) =>
        new(to, Span(ms))
        {
            BeginTime = Span(delay),
            EasingFunction = ease ?? new CubicEase { EasingMode = EasingMode.EaseOut }
        };

    /// <summary>Muncul dari tepi asalnya (origin) sambil membesar sedikit.</summary>
    public static void Reveal(FrameworkElement element, Point origin, double delay = 0)
    {
        delay += 60; // beri jendela waktu menggambar dulu
        var scale = new ScaleTransform(.92, .92);
        element.RenderTransform = scale;
        element.RenderTransformOrigin = origin;
        element.BeginAnimation(UIElement.OpacityProperty, null);
        element.Opacity = 0;
        element.BeginAnimation(UIElement.OpacityProperty, Anim(1, 340, delay));
        var grow = Anim(1, 480, delay, new QuinticEase { EasingMode = EasingMode.EaseOut });
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
    }

    /// <summary>Menciut ke tepi asalnya lalu memudar.</summary>
    public static void Conceal(FrameworkElement element, Point origin, double delay = 0)
    {
        if (element.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
            element.RenderTransform = scale = new ScaleTransform(1, 1);
        element.RenderTransformOrigin = origin;
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        element.BeginAnimation(UIElement.OpacityProperty, Anim(0, 240, delay, ease));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, Anim(.92, 260, delay, ease));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Anim(.92, 260, delay, ease));
    }
}
