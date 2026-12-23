using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BattleMode.Views;

/// <summary>Kapsul kecil untuk Ctrl+Alt+J selagi widget tertutup: mata Ava, status, dan jawabannya.
/// Tidak mengambil fokus dan disembunyikan saat Ava memotret layar.</summary>
internal sealed class VoicePill
{
    private static VoicePill? _current;

    private readonly AvaEyes _eyes = new(24) { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _text = new() { FontSize = 14, Foreground = Hud.B("#E8F6F5"), TextWrapping = TextWrapping.Wrap,
        TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 96, Width = 300, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _capsule;
    private readonly Window _window;
    private int _timer;
    private bool _closed;

    private VoicePill()
    {
        var orbit = Hud.Orbit(60, _eyes);
        orbit.Margin = new Thickness(0, 0, 14, 0);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(orbit);
        row.Children.Add(_text);
        _capsule = Hud.Panel(row);
        _capsule.CornerRadius = new CornerRadius(40);
        _capsule.Padding = new Thickness(12, 10, 22, 10);
        _capsule.Margin = new Thickness(16);
        _capsule.Opacity = 0;
        _window = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, Topmost = true,
            ShowInTaskbar = false, ShowActivated = false, SizeToContent = SizeToContent.WidthAndHeight,
            FontFamily = new FontFamily("Bahnschrift, Segoe UI"), Content = _capsule
        };
        // Tengah bawah; tepi bawahnya tetap saat teks bertambah.
        _window.SizeChanged += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            _window.Left = area.Left + (area.Width - _window.ActualWidth) / 2;
            _window.Top = area.Bottom - _window.ActualHeight - 8;
        };
        _window.Closed += (_, _) => { _closed = true; if (_current == this) _current = null; };
        _window.Show();
        Hud.Reveal(_capsule, new Point(.5, 1));
    }

    /// <summary>Pakai kapsul yang masih terbuka, atau buat baru.</summary>
    public static VoicePill Open()
    {
        var pill = _current ??= new VoicePill();
        pill._timer++; // batalkan rencana tutup
        return pill;
    }

    public void Update(string? text, Mood mood, Mood emotion)
    {
        if (_closed) return;
        if (text != null) _text.Text = text;
        _eyes.Emotion = emotion;
        _eyes.Set(mood);
    }

    public async void CloseAfter(int ms)
    {
        var id = ++_timer;
        await Task.Delay(ms);
        if (id == _timer) Close();
    }

    public async void Close()
    {
        if (_closed) return;
        _closed = true;
        if (_current == this) _current = null;
        Hud.Conceal(_capsule, new Point(.5, 1));
        await Task.Delay(Hud.Ms(280));
        _window.Close();
    }

    /// <summary>Supaya kapsul tidak ikut terpotret.</summary>
    public static void SetHidden(bool hidden)
    {
        if (_current != null) _current._window.Opacity = hidden ? 0 : 1;
    }
}
