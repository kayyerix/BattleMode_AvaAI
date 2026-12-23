using System;

namespace BattleMode.Services;

/// <summary>Kalimat tetap Ava. Direkam sekali saat online, lalu bisa diputar tanpa internet.</summary>
public static class Lines
{
    public const string Stop = "Understood, Sir. Standing by.";
    public const string Offline = "I'm offline, Sir. I've put what I know on your screen.";

    public static readonly string[] Intro =
    {
        "Ava online. All systems are yours, Sir.",
        "Battle mode engaged. Let's make today count.",
        "Wide awake and ready. What are we conquering, Sir?"
    };

    public static string Reminder(string title, DateTime at) =>
        FormattableString.Invariant($"Heads up, Sir. {title} starts soon, at {at:HH:mm}.");
}
