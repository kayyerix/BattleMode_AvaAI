using System;

namespace BattleMode.Models;

/// <summary>User settings, stored as JSON in %APPDATA%\BattleMode\settings.json.</summary>
public sealed class AppSettings
{
    public int CountdownSeconds { get; set; } = 5;

    public bool ActivationEnabled { get; set; } = true;
    public bool VoiceEnabled { get; set; } = true;
    public bool SoundEffectsEnabled { get; set; } = true;
    public bool MusicEnabled { get; set; } = true;
    public bool AutomaticStartup { get; set; } = true;

    /// <summary>Volumes are 0.0 - 1.0.</summary>
    public double VoiceVolume { get; set; } = 1.0;
    public double SoundEffectsVolume { get; set; } = 0.7;
    public double MusicVolume { get; set; } = 0.7;

    /// <summary>Share of the music volume left while the AI listens or speaks. 0.12 = 12%.</summary>
    public double MusicDuckLevel { get; set; } = 0.12;

    /// <summary>Relative paths are resolved against the application folder.</summary>
    public string MusicFilePath { get; set; } = @"%USERPROFILE%\Music\intro.mp3";

    /// <summary>Global shortcuts, e.g. "Ctrl+Alt+B". Restart the app after editing.</summary>
    public string StartHotkey { get; set; } = "Ctrl+Alt+B";
    public string StopHotkey { get; set; } = "Ctrl+Alt+X";

    /// <summary>How long the "BATTLE MODE ACTIVATED" screen stays up after the music starts.</summary>
    public double ActivatedHoldSeconds { get; set; } = 6;

    /// <summary>Second in the opening song where the drop hits, and audio output delay compensation.</summary>
    public double DropSeconds { get; set; } = 5.0;
    public int LatencyMs { get; set; }

    public AppSettings Clone() => (AppSettings)MemberwiseClone();

    /// <summary>Clamps every value into a safe range so a hand-edited file can never break startup.</summary>
    public void Normalize()
    {
        CountdownSeconds = Math.Clamp(CountdownSeconds, 3, 60);
        VoiceVolume = Clamp01(VoiceVolume);
        SoundEffectsVolume = Clamp01(SoundEffectsVolume);
        MusicVolume = Clamp01(MusicVolume);
        MusicDuckLevel = double.IsNaN(MusicDuckLevel) ? 0.12 : Math.Clamp(MusicDuckLevel, 0.0, 1.0);
        DropSeconds = double.IsNaN(DropSeconds) ? 5.0 : Math.Clamp(DropSeconds, 1, 60);
        LatencyMs = Math.Clamp(LatencyMs, -200, 200);
        ActivatedHoldSeconds = Math.Clamp(ActivatedHoldSeconds, 2, 30);
        if (string.IsNullOrWhiteSpace(MusicFilePath)) MusicFilePath = @"%USERPROFILE%\Music\intro.mp3";
        if (string.IsNullOrWhiteSpace(StartHotkey)) StartHotkey = "Ctrl+Alt+B";
        if (string.IsNullOrWhiteSpace(StopHotkey)) StopHotkey = "Ctrl+Alt+X";
    }

    private static double Clamp01(double v) => double.IsNaN(v) ? 0.7 : Math.Clamp(v, 0.0, 1.0);
}
