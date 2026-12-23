using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace BattleMode.Views;

/// <summary>Muncul singkat saat Ctrl+Alt+X: Ava memejamkan mata dan bersiaga.</summary>
internal static class StopToast
{
    public static async void Show()
    {
        var eyes = new AvaEyes(52) { Margin = new Thickness(0, 0, 14, 0) };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(eyes);
        row.Children.Add(new TextBlock { Text = "Standing by", FontSize = 20, VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(Color.FromRgb(232, 246, 245)) });
        var window = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, Topmost = true,
            ShowInTaskbar = false, ShowActivated = false, SizeToContent = SizeToContent.WidthAndHeight,
            Content = new Border { Child = row, CornerRadius = new CornerRadius(40), Padding = new Thickness(22, 10, 28, 10),
                Background = new SolidColorBrush(Color.FromArgb(245, 11, 18, 24)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(90, 94, 230, 208)), BorderThickness = new Thickness(1) }
        };
        window.Loaded += (_, _) =>
        {
            window.Left = SystemParameters.WorkArea.Left + (SystemParameters.WorkArea.Width - window.ActualWidth) / 2;
            window.Top = SystemParameters.WorkArea.Top + 24;
            window.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        };
        window.Show();
        await System.Threading.Tasks.Task.Delay(900);
        eyes.Set(Mood.Asleep);
        await System.Threading.Tasks.Task.Delay(1100);
        window.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(300)));
        await System.Threading.Tasks.Task.Delay(320);
        window.Close();
    }
}
