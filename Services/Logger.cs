using System;
using System.IO;

namespace BattleMode.Services;

/// <summary>Tiny file logger: %APPDATA%\BattleModeData\battlemode.log (rotates at 512 KB).</summary>
public static class Logger
{
    private static readonly object Gate = new();

    public static string LogPath => Path.Combine(ConfigurationService.DataDirectory, "battlemode.log");

    public static void Info(string message) => Write("INFO ", message);
    public static void Warn(string message) => Write("WARN ", message);
    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex == null ? message : $"{message} :: {ex.GetType().Name}: {ex.Message}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(ConfigurationService.DataDirectory);
                var info = new FileInfo(LogPath);
                if (info.Exists && info.Length > 512 * 1024)
                    File.Move(LogPath, LogPath + ".old", true);
                File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level} {message}{Environment.NewLine}");
            }
        }
        catch (Exception)
        {
            // The logger is the one place where failures are deliberately ignored:
            // a full disk or locked log file must never break the activation sequence.
        }
    }
}
