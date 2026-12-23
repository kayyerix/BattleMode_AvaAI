using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using BattleMode.Services;

namespace BattleMode.Views;

/// <summary>Animated "now playing" player. Drag to move, scroll for volume, double-click for mini mode.</summary>
public partial class PlayerWindow : Window
{
    private const int BarCount = 36;

    private readonly AudioService _audio;
    private readonly OutputMeter _meter = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private string? _shownPath = "";
    private double _loudest = 0.05, _scrollX;
    private int _messageFrames;
    private bool _dismissing, _revealed;

    public PlayerWindow(AudioService audio, Action previous, Action playPause, Action next, Action stop,
        Action<double> changeVolume)
    {
        InitializeComponent();
        Card.Background = Hud.Glass();
        _audio = audio;
        Left = SystemParameters.WorkArea.Left + (SystemParameters.WorkArea.Width - Width) / 2;
        Top = SystemParameters.WorkArea.Top;

        for (int i = 0; i < BarCount; i++)
        {
            var bar = new Rectangle { Width = 5, Height = 3, RadiusX = 2, RadiusY = 2,
                Margin = new Thickness(0, 0, 3, 0), VerticalAlignment = VerticalAlignment.Bottom };
            bar.SetResourceReference(Shape.FillProperty, "Accent");
            Bars.Children.Add(bar);
        }

        PrevButton.Click += (_, _) => previous();
        PlayButton.Click += (_, _) => playPause();
        NextButton.Click += (_, _) => next();
        StopButton.Click += (_, _) => stop();
        CloseButton.Click += (_, _) => Dismiss();

        Card.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2)
                Controls.Visibility = Controls.IsVisible ? Visibility.Collapsed : Visibility.Visible;
            else DragMove();
        };
        MouseWheel += (_, e) =>
        {
            changeVolume(e.Delta > 0 ? 0.05 : -0.05);
            Header.Text = $"VOLUME {_audio.Volume:P0}";
            _messageFrames = 30;
        };

        _timer.Tick += (_, _) => Draw();
        Closed += (_, _) => _timer.Stop();
        _timer.Start();
    }

    public void Reveal()
    {
        if (_revealed || _dismissing) return;
        _revealed = true;
        Animate(0, 1);
    }

    /// <summary>Shrinks away, then closes.</summary>
    public void Dismiss()
    {
        if (_dismissing) return;
        _dismissing = true;
        if (_revealed) Animate(1, 0, Close);
        else Close();
    }

    private void Animate(double from, double to, Action? done = null)
    {
        var ease = new CubicEase { EasingMode = to > from ? EasingMode.EaseOut : EasingMode.EaseIn };
        var fade = new DoubleAnimation(from, to, TimeSpan.FromSeconds(0.32)) { EasingFunction = ease };
        // hanya membesar sedikit, supaya menyambung dengan panel intro yang menciut di posisi ini
        var grow = new DoubleAnimation(.9 + .1 * from, .9 + .1 * to, TimeSpan.FromSeconds(0.32)) { EasingFunction = ease };
        if (done != null) fade.Completed += (_, _) => done();
        Pop.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        Pop.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        Card.BeginAnimation(OpacityProperty, fade);
    }

    private void Seek_Click(object sender, MouseButtonEventArgs e)
    {
        _audio.SeekTo(e.GetPosition(SeekBar).X / SeekBar.ActualWidth);
        e.Handled = true; // do not drag the window
    }

    // Runs about 30 times per second.
    private void Draw()
    {
        if (_audio.CurrentPath != _shownPath) ShowSong(_audio.CurrentPath);

        bool playing = _audio.IsMusicPlaying && !_audio.IsPaused;
        if (_messageFrames > 0) _messageFrames--;
        else Header.Text = !_audio.IsMusicPlaying ? "MUSIC STOPPED"
            : _audio.IsPaused ? "PAUSED" : "BATTLE MODE  •  NOW PLAYING";
        PlayButton.Content = playing ? "\uE769" : "\uE768";

        // beat: loudness relative to the loudest recent moment
        double peak = playing ? _meter.Peak : 0;
        _loudest = Math.Max(Math.Max(peak, _loudest * 0.995), 0.05);
        double level = peak / _loudest;
        for (int i = 0; i < BarCount; i++)
        {
            var bar = (Rectangle)Bars.Children[i];
            double shape = 0.45 + 0.55 * Math.Sin(Math.PI * (i + 0.5) / BarCount);
            double target = 3 + 31 * level * level * shape * (0.4 + 0.6 * Random.Shared.NextDouble());
            bar.Height = Math.Max(target, bar.Height * 0.82); // jump up fast, fall slowly
        }
        Glow.BlurRadius = 18 + 24 * level * level;
        if (playing) Spin.Angle = (Spin.Angle + 1.5) % 360;

        // long titles scroll sideways
        if (SongText.ActualWidth > TitleBox.ActualWidth)
        {
            _scrollX -= 1;
            if (_scrollX < -SongText.ActualWidth) _scrollX = TitleBox.ActualWidth;
        }
        else _scrollX = 0;
        Canvas.SetLeft(SongText, _scrollX);

        var now = _audio.Position;
        var total = _audio.Duration;
        TimeNow.Text = now.ToString(@"m\:ss");
        TimeTotal.Text = total.ToString(@"m\:ss");
        Progress.Width = total > TimeSpan.Zero ? SeekBar.ActualWidth * Math.Min(1, now / total) : 0;
    }

    private void ShowSong(string? path)
    {
        _shownPath = path;
        _scrollX = 0;

        // "Artist - Title.mp3" is shown on two lines
        var parts = (_audio.CurrentSong ?? "No music").Split(" - ", 2);
        SongText.Text = parts[^1];
        ArtistText.Text = parts.Length == 2 ? parts[0] : "";

        var image = path == null ? null : CoverArt.Load(path);
        var color = image == null ? Color.FromRgb(0x5E, 0xE6, 0xD0) : CoverArt.MainColor(image);
        Resources["Accent"] = new SolidColorBrush(color);
        Glow.Color = color;
        Note.Visibility = image == null ? Visibility.Visible : Visibility.Collapsed;
        if (image == null) Cover.SetResourceReference(Shape.FillProperty, "Accent");
        else Cover.Fill = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
    }
}
