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
    private bool _closed, _done, _activated;
    private const int BarCount = 41, GapFrom = 13, GapTo = 27; // bilah tengah memberi ruang angka
    private readonly ScaleTransform[] _bars = new ScaleTransform[BarCount];
    private readonly OutputMeter _meter = new();
    private readonly System.Windows.Threading.DispatcherTimer _wave = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private double _loudest = 0.05, _phase;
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
        Shell.Background = Views.Hud.Glass();
        RingHost.Children.Insert(0, Views.Hud.Orbit(256));
        BuildWave();
        EyeHost.Child = _eyes;
        _eyes.Set(Views.Mood.Asleep);
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        Activate();
        var open = new BackEase { Amplitude = .3, EasingMode = EasingMode.EaseOut };
        Unfold.BeginAnimation(ScaleTransform.ScaleXProperty, Views.Hud.Anim(1, 520, 0, open));
        Unfold.BeginAnimation(ScaleTransform.ScaleYProperty, Views.Hud.Anim(1, 460));
        Stage.BeginAnimation(OpacityProperty, Views.Hud.Anim(1, 350, 280));
        _wave.Start();
        _ = WakeAsync();
        _ = RunSequenceAsync();
    }

    /// <summary>Ava bangun selama hitung mundur.</summary>
    private async Task WakeAsync()
    {
        foreach (var (mood, text, ms) in new[] { (Views.Mood.Asleep, "Waking up", 700), (Views.Mood.Curious, "Checking your agenda", 1100),
            (Views.Mood.Thinking, "Warming up my voice", 1100), (Views.Mood.Determined, "Get ready, Sir", 1600) })
        {
            if (_closed || _done || _activated) return;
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
        _wave.Stop();
        _cts.Cancel();
        if (!_done) AvaVoice.Stop();
        _audio.SetDucked(false);
    }

    public void Abort()
    {
        if (!_closed) Close();
    }

    /// <summary>Ctrl+Alt+X: semua berhenti seketika, lalu jendela menciut ke arah kapsul "Standing by".</summary>
    public async void StandDown()
    {
        if (_closed || !IsHitTestVisible) return;
        IsHitTestVisible = false;
        _done = true; // suara "Standing by" tidak boleh ikut dipotong saat jendela ditutup
        _cts.Cancel();
        AvaVoice.Stop();
        _wave.Stop();
        _eyes.Set(Views.Mood.Asleep);
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        Stage.BeginAnimation(OpacityProperty, Views.Hud.Anim(0, 200));
        Unfold.BeginAnimation(ScaleTransform.ScaleXProperty, Views.Hud.Anim(.55, 340, 60, ease));
        Unfold.BeginAnimation(ScaleTransform.ScaleYProperty, Views.Hud.Anim(.17, 340, 60, ease));
        BeginAnimation(OpacityProperty, Views.Hud.Anim(0, 180, 250));
        await Task.Delay(450);
        Abort();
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

            int shown = -1;
            _countdown.Frame += (_, remaining, fraction) =>
            {
                DrawArc(1 - fraction);
                if (remaining == shown) return;
                shown = remaining;
                CountText.Text = remaining.ToString();
                var pop = new DoubleAnimation(1.3, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = new CubicEase() };
                CountScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
                CountScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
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

            await HandOffAsync(ct);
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

    /// <summary>Panel menciut jadi seukuran player, lalu player mengambil alih di posisi yang sama.</summary>
    private async Task HandOffAsync(CancellationToken ct)
    {
        _wave.Stop();
        Stage.BeginAnimation(OpacityProperty, Views.Hud.Anim(0, 200));
        await Task.Delay(180, ct);
        Shell.CornerRadius = new CornerRadius(28);
        Island.BeginAnimation(HeightProperty, Views.Hud.Anim(196, 420, 0, new CubicEase { EasingMode = EasingMode.EaseInOut }));
        await Task.Delay(430, ct);
        _done = true;
        Completed?.Invoke(this, EventArgs.Empty);
        BeginAnimation(OpacityProperty, Views.Hud.Anim(0, 320));
        await Task.Delay(340, ct);
        Close();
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
    private void DrawArc(double left) => Arc.Data = Views.Hud.Arc(128, 126, left);

    private void BuildWave()
    {
        for (int i = 0; i < BarCount; i++)
        {
            var scale = _bars[i] = new ScaleTransform(1, .08);
            Wave.Children.Add(new Rectangle
            {
                Width = 4, Height = 56, RadiusX = 2, RadiusY = 2, Margin = new Thickness(2.5, 0, 2.5, 0), Fill = Arc.Stroke,
                VerticalAlignment = VerticalAlignment.Center, RenderTransform = scale, RenderTransformOrigin = new Point(.5, .5),
                Opacity = i > GapFrom - 1 && i < GapTo + 1 ? 0 : 1
            });
        }
        _wave.Tick += (_, _) => DrawWave();
    }

    /// <summary>Gelombang simetris dari tengah; mengikuti keras suara, atau berdenyut pelan saat hening.</summary>
    private void DrawWave()
    {
        double peak = _audio.IsMusicPlaying ? _meter.Peak : 0;
        _loudest = Math.Max(Math.Max(peak, _loudest * 0.995), 0.05);
        double level = peak / _loudest;
        _phase += 0.18;
        for (int i = 0; i < BarCount; i++)
        {
            double d = Math.Abs(i - BarCount / 2) / (BarCount / 2.0); // 0 tengah, 1 ujung
            double ripple = 0.5 + 0.5 * Math.Sin(_phase - d * 9);
            double target = 0.08 + (1 - 0.7 * d) * (0.14 * ripple + 0.78 * level * level * (0.4 + 0.6 * ripple));
            _bars[i].ScaleY = Math.Max(target, _bars[i].ScaleY * 0.84);
        }
    }

    /// <summary>Hitung mundur habis: gelombang kejut, angka lenyap, gelombang menyatu di tengah.</summary>
    private void ShowActivated(bool music)
    {
        _activated = true;
        DrawArc(1);
        Arc.Stroke = Views.Hud.B("#C9FFF5");

        Shockwave(Shock1, 0);
        Shockwave(Shock2, 140);

        CountText.BeginAnimation(OpacityProperty, Views.Hud.Anim(0, 220));
        CountScale.BeginAnimation(ScaleTransform.ScaleXProperty, Views.Hud.Anim(2, 260));
        CountScale.BeginAnimation(ScaleTransform.ScaleYProperty, Views.Hud.Anim(2, 260));
        for (int i = GapFrom; i <= GapTo; i++)
            Wave.Children[i].BeginAnimation(OpacityProperty, Views.Hud.Anim(1, 200, 160 + Math.Abs(i - BarCount / 2) * 30));
        if (music) _loudest = 0.05;

        var punch = new DoubleAnimation(1, 1.04, TimeSpan.FromMilliseconds(150)) { AutoReverse = true };
        Unfold.BeginAnimation(ScaleTransform.ScaleXProperty, punch);
        Unfold.BeginAnimation(ScaleTransform.ScaleYProperty, punch);

        Title.Text = "Battle mode active";
        Detail.Text = $"Initialization complete. {_stopKey} stops the music.";
        Title.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(380)));
        Detail.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(520)));
        _eyes.Set(Views.Mood.Excited);
    }

    private static void Shockwave(Ellipse ring, double delay)
    {
        var scale = new ScaleTransform(1, 1);
        ring.RenderTransform = scale;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, Views.Hud.Anim(1.35, 650, delay));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Views.Hud.Anim(1.35, 650, delay));
        ring.BeginAnimation(OpacityProperty, new DoubleAnimation(.9, 0, TimeSpan.FromMilliseconds(650))
            { BeginTime = TimeSpan.FromMilliseconds(delay) });
    }
}
