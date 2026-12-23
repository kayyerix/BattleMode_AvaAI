using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace BattleMode.Views;

/// <summary>Kapsul singkat saat Ctrl+Alt+X: Ava memejamkan mata dan bersiaga.</summary>
internal static class StopToast
{
    private static Window? _current;

    /// <param name="delay">Jeda sebelum muncul, supaya intro sempat menciut ke posisi kapsul.</param>
    public static async void Show(int delay = 0)
    {
        _current?.Close();
        var eyes = new AvaEyes(24) { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var orbit = Hud.Orbit(60, eyes);
        orbit.Margin = new Thickness(0, 0, 14, 0);

        var drain = new ScaleTransform(1, 1);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Width = 150 };
        text.Children.Add(new TextBlock { Text = "Standing by", FontSize = 20, Foreground = Hud.B("#E8F6F5") });
        text.Children.Add(new Rectangle { Height = 2, RadiusX = 1, RadiusY = 1, Fill = Hud.B("#5EE6D0"), Margin = new Thickness(0, 6, 0, 0),
            RenderTransform = drain, RenderTransformOrigin = new Point(.5, .5) });

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(orbit);
        row.Children.Add(text);
        var capsule = Hud.Panel(row);
        capsule.CornerRadius = new CornerRadius(42);
        capsule.Padding = new Thickness(12, 10, 26, 10);
        capsule.Margin = new Thickness(24); // ruang untuk pantulan animasi
        capsule.Opacity = 0;

        var window = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, Topmost = true,
            ShowInTaskbar = false, ShowActivated = false, SizeToContent = SizeToContent.WidthAndHeight,
            FontFamily = new FontFamily("Bahnschrift, Segoe UI"), Content = capsule, Opacity = 0
        };
        window.Loaded += (_, _) =>
        {
            window.Left = SystemParameters.WorkArea.Left + (SystemParameters.WorkArea.Width - window.ActualWidth) / 2;
            window.Top = SystemParameters.WorkArea.Top;
            window.Opacity = 1;
        };
        var closed = false;
        window.Closed += (_, _) => { closed = true; if (_current == window) _current = null; };
        _current = window;
        window.Show();

        await Task.Delay(delay);
        if (closed) return;
        Hud.Reveal(capsule, new Point(.5, 0));
        drain.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(1900)) { BeginTime = TimeSpan.FromMilliseconds(200) });
        await Task.Delay(900);
        eyes.Set(Mood.Asleep);
        await Task.Delay(1200);
        if (closed) return;
        Hud.Conceal(capsule, new Point(.5, 0));
        await Task.Delay(Hud.Ms(280));
        if (!closed) window.Close();
    }
}
