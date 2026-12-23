using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Threading;

namespace BattleMode.Services;

public enum Sfx { Startup, Tick, CountdownComplete, Activated }

public enum MusicResult { Started, FileMissing, Failed }

/// <summary>
/// Three independent audio channels built on WPF MediaPlayer (no extra dependencies):
/// voice (one pre-generated file), sound effects (many short WAVs) and music (one user-owned file).
/// All methods must be called on the UI thread.
/// </summary>
public sealed class AudioService : IDisposable
{
    private static readonly string AudioDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Audio");

    private MediaPlayer? _voice;
    private TaskCompletionSource? _voiceDone;
    private bool _voicePlaying;

    private readonly List<MediaPlayer> _sfx = new();

    private NAudioPlayer? _music;
    private double _duck = 1;
    private DispatcherTimer? _fadeTimer;
    private bool _disposed;

    private static readonly string[] MusicExtensions = { ".mp3", ".wav", ".m4a", ".wma", ".aac" };
    private readonly List<string> _history = new(); // songs in the order they were played
    private int _position = -1;                     // current song in _history
    private bool _navigating;                       // true while replaying a history entry
    private readonly HashSet<string> _played = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _broken = new(StringComparer.OrdinalIgnoreCase);

    public string? CurrentPath => IsMusicPlaying && _position >= 0 ? _history[_position] : null;
    public bool IsPaused { get; private set; }
    public double Volume => _music?.Volume ?? 0;
    public TimeSpan Position => _music?.Position ?? TimeSpan.Zero;
    public TimeSpan Duration =>
        _music?.Total ?? TimeSpan.Zero;

    /// <summary>How much of the music volume stays while the AI listens or speaks (0..1).</summary>
    public double DuckLevel { get; set; } = 0.12;

    private double _duckTarget = 1;
    private DispatcherTimer? _duckTimer;

    /// <summary>Fades the music down (quickly) or back up (gently) around speech.</summary>
    public void SetDucked(bool on)
    {
        double to = on ? Clamp(DuckLevel) : 1;
        if (to == _duckTarget) return;
        _duckTarget = to;
        _duckTimer?.Stop();

        double from = _duck, seconds = on ? 0.4 : 1.2;
        var clock = Stopwatch.StartNew();
        var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(30) };
        timer.Tick += (_, _) =>
        {
            double t = Math.Min(1.0, clock.Elapsed.TotalSeconds / seconds);
            _duck = from + (to - from) * t;
            if (_music != null) _music.Duck = _duck;
            if (t >= 1.0) timer.Stop();
        };
        _duckTimer = timer;
        timer.Start();
    }

    /// <summary>Pauses or resumes. After the music was stopped, starts the last song again.</summary>
    public bool TogglePause(double volume)
    {
        if (_music == null) return _position >= 0 && PlayFromHistory(_position, volume);
        IsPaused = !IsPaused;
        if (IsPaused) _music.Pause(); else _music.Play();
        return true;
    }

    public void SeekTo(double fraction)
    {
        if (_music != null && Duration > TimeSpan.Zero) _music.Position = Duration * Math.Clamp(fraction, 0, 1);
    }

    public void ChangeVolume(double step)
    {
        if (_music == null) return;
        _fadeTimer?.Stop(); // the user's choice wins over a running fade-in
        _music.Volume = Clamp(_music.Volume + step);
    }

    /// <summary>Short status text for the UI: "PLAYING", "ENDED", "FAILED TO PLAY", "FILE NOT FOUND".</summary>
    public event Action<string>? MusicStatusChanged;

    /// <summary>Raised when music ends on its own or fails (not when StopAll is called).</summary>
    public event EventHandler? MusicStopped;

    public bool IsMusicPlaying { get; private set; }

    /// <summary>File name (without extension) of the playing song, or null when stopped.</summary>
    public string? CurrentSong =>
        IsMusicPlaying && _position >= 0 ? Path.GetFileNameWithoutExtension(_history[_position]) : null;

    // ---------------------------------------------------------------- paths

    public static string? FindVoiceFile()
    {
        foreach (var name in new[] { "voice.mp3", "voice.wav" })
        {
            var p = Path.Combine(AudioDir, name);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    public static string ResolveMusicPath(string configured)
    {
        var expanded = Environment.ExpandEnvironmentVariables(configured.Trim());
        return Path.IsPathRooted(expanded) ? expanded : Path.Combine(AppContext.BaseDirectory, expanded);
    }

    private static string SfxFile(Sfx sfx) => sfx switch
    {
        Sfx.Startup => "startup.wav",
        Sfx.Tick => "tick.wav",
        Sfx.CountdownComplete => "countdown_complete.wav",
        Sfx.Activated => "activated.wav",
        _ => throw new ArgumentOutOfRangeException(nameof(sfx))
    };

    private static double Clamp(double v) => Math.Clamp(v, 0.0, 1.0);

    // ---------------------------------------------------------------- voice

    /// <summary>Opens the narration file and returns its duration, or null if missing/unplayable.</summary>
    public async Task<TimeSpan?> PrepareVoiceAsync(CancellationToken ct)
    {
        StopVoice();
        var path = FindVoiceFile();
        if (path == null)
        {
            Logger.Warn($"Voice file not found in {AudioDir} (expected voice.mp3 or voice.wav). Run Scripts\\GenerateVoice.ps1.");
            return null;
        }

        var opened = new TaskCompletionSource<TimeSpan?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new MediaPlayer { Volume = 0 };

        player.MediaOpened += (_, _) =>
            opened.TrySetResult(player.NaturalDuration.HasTimeSpan ? player.NaturalDuration.TimeSpan : TimeSpan.FromSeconds(6));
        player.MediaFailed += (_, e) =>
        {
            Logger.Error($"Voice file could not be played: {path}", e.ErrorException);
            opened.TrySetResult(null);
            done.TrySetResult();
        };
        player.MediaEnded += (_, _) =>
        {
            _voicePlaying = false;
            done.TrySetResult();
        };

        try
        {
            player.Open(new Uri(path, UriKind.Absolute));
        }
        catch (Exception ex)
        {
            Logger.Error("Voice file could not be opened.", ex);
            player.Close();
            return null;
        }

        var winner = await Task.WhenAny(opened.Task, Task.Delay(TimeSpan.FromSeconds(4), ct));
        if (winner != opened.Task || opened.Task.Result == null)
        {
            if (winner != opened.Task) Logger.Warn("Voice file did not open within 4 seconds.");
            player.Close();
            return null;
        }

        _voice = player;
        _voiceDone = done;
        return opened.Task.Result;
    }

    public bool PlayVoice(double volume)
    {
        if (_voice == null || _disposed) return false;
        _voice.Volume = Clamp(volume);
        _voicePlaying = true;
        _voice.Play();
        return true;
    }

    /// <summary>Waits for the narration to finish naturally (or for the timeout).</summary>
    public async Task WaitForVoiceEndAsync(TimeSpan timeout, CancellationToken ct)
    {
        var done = _voiceDone;
        if (done == null || !_voicePlaying) return;
        await Task.WhenAny(done.Task, Task.Delay(timeout, ct));
        ct.ThrowIfCancellationRequested();
    }

    private void StopVoice()
    {
        _voicePlaying = false;
        _voiceDone?.TrySetResult();
        _voiceDone = null;
        if (_voice != null)
        {
            _voice.Stop();
            _voice.Close();
            _voice = null;
        }
    }

    // ---------------------------------------------------------------- sound effects

    public bool PlaySfx(Sfx sfx, double volume)
    {
        if (_disposed) return false;
        var path = Path.Combine(AudioDir, SfxFile(sfx));
        if (!File.Exists(path))
        {
            Logger.Warn($"Sound effect missing: {path}");
            return false;
        }

        var player = new MediaPlayer { Volume = Clamp(volume) };
        void Cleanup()
        {
            player.Close();
            _sfx.Remove(player);
        }
        player.MediaEnded += (_, _) => Cleanup();
        player.MediaFailed += (_, e) =>
        {
            Logger.Error($"Sound effect failed: {path}", e.ErrorException);
            Cleanup();
        };

        _sfx.Add(player);
        try
        {
            player.Open(new Uri(path, UriKind.Absolute));
            player.Play();
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error($"Sound effect could not be started: {path}", ex);
            Cleanup();
            return false;
        }
    }

    // ---------------------------------------------------------------- music

    public MusicResult PlayMusic(string configuredPath, double targetVolume, double fadeSeconds)
    {
        StopMusic();
        if (_disposed) return MusicResult.Failed;

        var path = ResolveMusicPath(configuredPath);
        if (!File.Exists(path))
        {
            Logger.Warn($"Music file not found: {path}");
            MusicStatusChanged?.Invoke("FILE NOT FOUND");
            return MusicResult.FileMissing;
        }

        try
        {
            var player = new NAudioPlayer { Volume = 0, Duck = _duck };
            player.MediaOpened += (_, _) =>
            {
                if (ReferenceEquals(_music, player)) MusicStatusChanged?.Invoke("PLAYING");
            };
            player.MediaFailed += (_, error) =>
            {
                if (!ReferenceEquals(_music, player)) return;
                Logger.Error($"Music file could not be played: {path}", error);
                _broken.Add(path);
                if (PlayNext(path, targetVolume)) return;
                StopMusic();
                MusicStatusChanged?.Invoke("FAILED TO PLAY");
                MusicStopped?.Invoke(this, EventArgs.Empty);
            };
            player.MediaEnded += (_, _) =>
            {
                if (!ReferenceEquals(_music, player)) return;
                if (PlayNext(path, player.Volume)) return;
                StopMusic();
                MusicStatusChanged?.Invoke("ENDED");
                MusicStopped?.Invoke(this, EventArgs.Empty);
            };

            _music = player;
            IsMusicPlaying = true;
            if (!_navigating)
            {
                if (_position < _history.Count - 1) _history.RemoveRange(_position + 1, _history.Count - _position - 1);
                _history.Add(path);
                _position = _history.Count - 1;
            }
            player.Open(path);
            player.Play();
            StartFade(player, Clamp(targetVolume), fadeSeconds);
            Logger.Info($"Music started: {path}");
            return MusicResult.Started;
        }
        catch (Exception ex)
        {
            Logger.Error("Music could not be started.", ex);
            StopMusic();
            return MusicResult.Failed;
        }
    }

    /// <summary>
    /// Plays a random other song from the same folder. Every song plays once before any repeats.
    /// Returns false if the folder has no other playable song.
    /// </summary>
    private bool PlayNext(string current, double volume)
    {
        if (_position < _history.Count - 1) return PlayFromHistory(_position + 1, volume);
        try
        {
            var folder = Path.GetDirectoryName(current);
            if (folder == null) return false;
            var others = Directory.GetFiles(folder)
                .Where(f => MusicExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                .Where(f => !string.Equals(f, current, StringComparison.OrdinalIgnoreCase) && !_broken.Contains(f))
                .ToList();
            if (others.Count == 0) return false;

            _played.Add(current);
            var fresh = others.Where(f => !_played.Contains(f)).ToList();
            if (fresh.Count == 0)
            {
                _played.Clear();
                fresh = others;
            }
            return PlayMusic(fresh[Random.Shared.Next(fresh.Count)], volume, 1.5) == MusicResult.Started;
        }
        catch (Exception ex)
        {
            Logger.Error("Could not pick the next song.", ex);
            return false;
        }
    }

    private bool PlayFromHistory(int index, double volume)
    {
        _position = index;
        _navigating = true;
        try { return PlayMusic(_history[index], volume, 0.5) == MusicResult.Started; }
        finally { _navigating = false; }
    }

    /// <summary>Skips forward. False if nothing has been played yet or there is no other song.</summary>
    public bool NextSong(double volume) => _position >= 0 && PlayNext(_history[_position], volume);

    /// <summary>Goes back one song; on the first song it starts that song again.</summary>
    public bool PreviousSong(double volume) => _position >= 0 && PlayFromHistory(Math.Max(0, _position - 1), volume);

    /// <summary>Ramps the playing music from its current volume to the target.</summary>
    public async void FadeMusicTo(double target, double seconds)
    {
        var player = _music;
        if (player == null) return;
        double from = player.Volume, to = Clamp(target);
        for (int i = 1; i <= 20; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(seconds / 20));
            if (!ReferenceEquals(_music, player)) return;
            player.Volume = from + (to - from) * i / 20;
        }
    }

    private void StartFade(NAudioPlayer player, double target, double seconds)
    {
        _fadeTimer?.Stop();
        if (seconds <= 0.05)
        {
            player.Volume = target;
            return;
        }

        var clock = Stopwatch.StartNew();
        var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) =>
        {
            double t = Math.Min(1.0, clock.Elapsed.TotalSeconds / seconds);
            player.Volume = target * (t * t * (3 - 2 * t)); // smoothstep fade-in
            if (t >= 1.0) timer.Stop();
        };
        _fadeTimer = timer;
        timer.Start();
    }

    private void StopMusic()
    {
        _fadeTimer?.Stop();
        _fadeTimer = null;
        IsMusicPlaying = false;
        IsPaused = false;
        if (_music != null)
        {
            var p = _music;
            _music = null;
            p.Stop();
            p.Close();
        }
    }

    // ---------------------------------------------------------------- stop / dispose

    /// <summary>Stops voice, every sound effect and the music immediately.</summary>
    public void StopAll()
    {
        StopVoice();
        foreach (var p in _sfx.ToArray())
        {
            p.Stop();
            p.Close();
        }
        _sfx.Clear();
        StopMusic();
    }

    public void Dispose()
    {
        if (_disposed) return;
        StopAll();
        _disposed = true;
    }
}
