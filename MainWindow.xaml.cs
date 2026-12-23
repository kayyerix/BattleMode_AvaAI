using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using BattleMode.Models;
using BattleMode.Services;

namespace BattleMode;

/// <summary>Top-center holographic system window that owns the activation sequence.</summary>
public partial class MainWindow : Window
{
    private readonly AppSettings _settings;
    private readonly AudioService _audio;
    private readonly CountdownService _countdown = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly string _stopKey;
    private bool _closed, _done;
    private readonly Views.AvaEyes _eyes = new(112);

    public event EventHandler? EmergencyRequested;

    /// <summary>The intro finished; the app switches to the player.</summary>
    public event EventHandler? Completed;

    public MainWindow(AppSettings settings, AudioService audio, string stopKey, string? warning)
    {
        InitializeComponent();
        _settings = settings;
        _audio = audio;
        _stopKey = stopKey;
        Left = SystemParameters.WorkArea.Left + (SystemParameters.WorkArea.Width - Width) / 2;
        Top = SystemParameters.WorkArea.Top;
        Detail.Text = warning ?? $"{stopKey} to cancel";
        CountText.Text = settings.CountdownSeconds.ToString();
        DrawArc(1);
        EyeHost.Child = _eyes;
        _eyes.Set(Views.Mood.Asleep);
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        Activate();
        Animate(Unfold, ScaleTransform.ScaleYProperty, 1, 0.45);
        _ = WakeAsync();
        _ = RunSequenceAsync();
    }

    /// <summary>Ava bangun selama hitung mundur.</summary>
    private async Task WakeAsync()
    {
        foreach (var (mood, text, ms) in new[] { (Views.Mood.Asleep, "Waking up", 700), (Views.Mood.Curious, "Checking your agenda", 1100),
            (Views.Mood.Thinking, "Warming up my voice", 1100), (Views.Mood.Determined, "Get ready, Sir", 1600) })
        {
            if (_closed || Bars.Visibility == Visibility.Visible) return;
            _eyes.Set(mood); Detail.Text = text;
            await Task.Delay(ms);
        }
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) EmergencyRequested?.Invoke(this, EventArgs.Empty);
    }

    private void StopButton_Click(object sender, RoutedEventArgs e) =>
        EmergencyRequested?.Invoke(this, EventArgs.Empty);

    private void Window_Closed(object? sender, EventArgs e)
    {
        _closed = true;
        _cts.Cancel();
        if (!_done) AvaVoice.Stop();
        _audio.SetDucked(false);
    }

    public void Abort()
    {
        if (!_closed) Close();
    }

    private async Task RunSequenceAsync()
    {
        var ct = _cts.Token;
        try
        {
            await Task.Delay(600, ct); // let the window render before anything starts

            double total = _settings.CountdownSeconds;

            // Voice: open it first so we know its length and can time it to end near zero.
            TimeSpan? voiceLength = null;
            if (_settings.VoiceEnabled)
            {
                voiceLength = await _audio.PrepareVoiceAsync(ct);
                if (voiceLength == null) Logger.Warn("Narration unavailable.");
            }
            // Voice and music start together; the music stays soft until the narration ends.
            bool voiceStarted = voiceLength != null && StartVoice();
            var music = MusicResult.Failed;
            if (_settings.MusicEnabled)
                music = _audio.PlayMusic(_settings.MusicFilePath, _settings.MusicVolume * 0.6, 1.0);
            bool hasDrop = music == MusicResult.Started;
            double dropAt = _settings.DropSeconds + _settings.LatencyMs / 1000.0;
            if (hasDrop) total = dropAt;

            if (_settings.VoiceEnabled && !voiceStarted) _ = AnnounceAsync(ct);

            _countdown.Frame += (_, remaining, fraction) =>
            {
                DrawArc(1 - fraction);
                CountText.Text = remaining.ToString();
            };

            bool finished = await _countdown.RunAsync(total, ct);
            if (!finished) return; // cancelled

            // ---- drop: follow the audio position, not the timer (give up after 3 s if audio stalls)
            if (hasDrop)
            {
                for (int i = 0; i < 200 && _audio.IsMusicPlaying && _audio.Position.TotalSeconds < dropAt; i++)
                    await Task.Delay(15, ct);
                _audio.FadeMusicTo(_settings.MusicVolume, 0.25);
            }

            // ---- completion
            ShowActivated(music == MusicResult.Started);

            if (voiceStarted && voiceLength != null)
                await _audio.WaitForVoiceEndAsync(TimeSpan.FromSeconds(voiceLength.Value.TotalSeconds + 3), ct);

            await Task.Delay(400, ct);

            double hold = _settings.ActivatedHoldSeconds;
            if (_settings.MusicEnabled && music != MusicResult.Started)
            {
                Detail.Text = music == MusicResult.FileMissing
                    ? "Music file not found. Choose one in Settings."
                    : "Music failed to start. See battlemode.log.";
                hold += 4;
            }

            await Task.Delay(TimeSpan.FromSeconds(hold), ct);

            Animate(Unfold, ScaleTransform.ScaleYProperty, 0, 0.35);
            await Task.Delay(450, ct);
            _done = true;
            Completed?.Invoke(this, EventArgs.Empty);
            Close();
        }
        catch (OperationCanceledException)
        {
            // emergency stop - nothing to do, Abort() closes the window
        }
        catch (Exception ex)
        {
            Logger.Error("Activation sequence failed.", ex);
            if (!_closed) Close(); // never leave a fullscreen window stuck on screen
        }
    }

    private async Task AnnounceAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(300, ct);
            _audio.SetDucked(true);
            var line = Lines.Intro[Random.Shared.Next(Lines.Intro.Length)];
            if (await AvaVoice.SpeakAsync(line) != VoiceResult.Cancelled) _audio.SetDucked(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Logger.Error("Intro voice failed.", ex); }
    }

    private bool StartVoice() => _audio.PlayVoice(_settings.VoiceVolume);

    /// <summary>Ring showing the share of time left (1 = full).</summary>
    private void DrawArc(double left)
    {
        const double c = 125, r = 121;
        double a = Math.Clamp(left, 0, 0.999) * 2 * Math.PI;
        var figure = new PathFigure { StartPoint = new Point(c, c - r) };
        figure.Segments.Add(new ArcSegment(new Point(c + r * Math.Sin(a), c - r * Math.Cos(a)),
            new Size(r, r), 0, a > Math.PI, SweepDirection.Clockwise, true));
        Arc.Data = new PathGeometry(new[] { figure });
    }

    /// <summary>The island grows and the ring turns into equalizer bars (moving only if music plays).</summary>
    private void ShowActivated(bool music)
    {
        CountText.Visibility = Visibility.Collapsed;
        Bars.Visibility = Visibility.Visible;
        double[] heights = { 14, 26, 20, 30, 16 };
        for (int i = 0; i < heights.Length; i++)
        {
            var bar = new Rectangle { Width = 4, Height = heights[i], Margin = new Thickness(1, 0, 1, 0),
                RadiusX = 2, RadiusY = 2, Fill = Arc.Stroke, VerticalAlignment = VerticalAlignment.Center };
            Bars.Children.Add(bar);
            if (music)
                Animate(bar, HeightProperty, 6, 0.28 + i * 0.07, true);
        }
        Unfold.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(1, 1.08, TimeSpan.FromMilliseconds(160)) { AutoReverse = true });
        Title.Text = "Battle mode active";
        Title.FontSize = 30;
        Detail.Text = $"Initialization complete. {_stopKey} stops the music.";
        Animate(Island, WidthProperty, 600, 0.45);
        Animate(Island, HeightProperty, 450, 0.45);
        _eyes.Set(Views.Mood.Excited);
    }

    private static void Animate(IAnimatable target, DependencyProperty property, double to, double seconds, bool loop = false)
    {
        var animation = new DoubleAnimation(to, TimeSpan.FromSeconds(seconds))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        if (loop)
        {
            animation.AutoReverse = true;
            animation.RepeatBehavior = RepeatBehavior.Forever;
        }
        target.BeginAnimation(property, animation);
    }
}
