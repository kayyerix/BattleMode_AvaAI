using System;
using System.Windows.Threading;
using NAudio.Wave;

namespace BattleMode.Services;

/// <summary>NAudio music player with the same surface AudioService used from MediaPlayer. UI thread only.</summary>
public sealed class NAudioPlayer
{
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private AudioFileReader? _reader;
    private WaveOutEvent? _output;
    private double _volume, _duck = 1;
    private bool _paused, _retried;

    public event EventHandler? MediaOpened;
    public event EventHandler? MediaEnded;
    public event Action<object?, Exception>? MediaFailed;

    public double Volume { get => _volume; set { _volume = Math.Clamp(value, 0, 1); Apply(); } }
    /// <summary>Multiplier on top of the user's volume while a voice is speaking.</summary>
    public double Duck { get => _duck; set { _duck = Math.Clamp(value, 0, 1); Apply(); } }
    public TimeSpan? Total => _reader?.TotalTime;

    public TimeSpan Position
    {
        get => _reader?.CurrentTime ?? TimeSpan.Zero;
        set { if (_reader != null) _reader.CurrentTime = value; }
    }

    private void Apply() { if (_reader != null) _reader.Volume = (float)(_volume * _duck); }

    public void Open(string path)
    {
        try
        {
            _reader = new AudioFileReader(path);
            Apply();
            CreateOutput();
            _ui.BeginInvoke(() => { if (_reader != null) MediaOpened?.Invoke(this, EventArgs.Empty); });
        }
        catch (Exception ex)
        {
            _ui.BeginInvoke(() => MediaFailed?.Invoke(this, ex));
        }
    }

    private void CreateOutput()
    {
        _output = new WaveOutEvent { DesiredLatency = 150 };
        _output.PlaybackStopped += OnStopped;
        _output.Init(_reader);
    }

    private void OnStopped(object? sender, StoppedEventArgs e)
    {
        if (!ReferenceEquals(sender, _output)) return;
        if (e.Exception == null) { MediaEnded?.Invoke(this, EventArgs.Empty); return; }
        // Output device lost (headset unplugged): rebuild once and continue from the same position.
        try
        {
            if (_retried) throw e.Exception;
            _retried = true;
            _output!.Dispose();
            CreateOutput();
            if (!_paused) _output!.Play();
        }
        catch (Exception ex) { MediaFailed?.Invoke(this, ex); }
    }

    public void Play() { _paused = false; _output?.Play(); }
    public void Pause() { _paused = true; _output?.Pause(); }
    public void Stop() { if (_output != null) { _output.PlaybackStopped -= OnStopped; _output.Stop(); } }

    public void Close()
    {
        Stop();
        _output?.Dispose();
        _reader?.Dispose();
        _output = null;
        _reader = null;
    }
}
