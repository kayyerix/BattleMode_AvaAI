using System;
using System.IO;
using System.Text.Json;
using BattleMode.Models;

namespace BattleMode.Services;

/// <summary>Loads and saves settings.json. Invalid files are backed up and replaced by defaults.</summary>
public sealed class ConfigurationService
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static string DataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BattleModeData");

    public static string SettingsPath => Path.Combine(DataDirectory, "settings.json");

    /// <summary>Set when the settings file had to be reset; shown to the user once.</summary>
    public string? LoadWarning { get; private set; }

    public AppSettings Load()
    {
        LoadWarning = null;
        try
        {
            if (!File.Exists(SettingsPath))
            {
                var fresh = new AppSettings();
                TrySave(fresh);
                return fresh;
            }

            var json = File.ReadAllText(SettingsPath);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, Options)
                           ?? throw new JsonException("settings.json is empty.");
            settings.Normalize();
            return settings;
        }
        catch (JsonException ex)
        {
            Logger.Error("settings.json is invalid - backing it up and using defaults.", ex);
            try { File.Copy(SettingsPath, SettingsPath + ".invalid", true); }
            catch (Exception copyEx) { Logger.Error("Could not back up the invalid settings file.", copyEx); }
            LoadWarning = "settings.json was invalid and has been reset to defaults (a copy was kept as settings.json.invalid).";
            var defaults = new AppSettings();
            TrySave(defaults);
            return defaults;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.Error("settings.json could not be read - using defaults for this session.", ex);
            LoadWarning = "Settings could not be read; defaults are in use for this session.";
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(DataDirectory);
        var tmp = SettingsPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Options));
        File.Move(tmp, SettingsPath, true);
    }

    private void TrySave(AppSettings settings)
    {
        try { Save(settings); }
        catch (Exception ex) { Logger.Error("Could not write settings.json.", ex); }
    }
}
