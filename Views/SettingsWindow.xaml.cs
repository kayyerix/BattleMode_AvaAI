using System;
using System.Windows;
using System.Windows.Controls;
using BattleMode.Models;
using BattleMode.Services;

namespace BattleMode.Views;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private bool _ready;

    private static App Host => (App)Application.Current;

    public SettingsWindow(AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        ActivationBox.IsChecked = _settings.ActivationEnabled;
        VoiceBox.IsChecked = _settings.VoiceEnabled;
        SfxBox.IsChecked = _settings.SoundEffectsEnabled;
        MusicBox.IsChecked = _settings.MusicEnabled;
        CountdownSlider.Value = _settings.CountdownSeconds;
        VoiceSlider.Value = Math.Round(_settings.VoiceVolume * 100);
        SfxSlider.Value = Math.Round(_settings.SoundEffectsVolume * 100);
        MusicSlider.Value = Math.Round(_settings.MusicVolume * 100);
        MusicPathBox.Text = _settings.MusicFilePath;

        var mode = StartupService.GetMode();
        StartupBox.IsChecked = mode != StartupMode.None;
        StartupStatus.Text = mode switch
        {
            StartupMode.TaskScheduler => "Currently enabled via Windows Task Scheduler (logon trigger).",
            StartupMode.RunKey => "Currently enabled via the Windows Run registry key (Task Scheduler was not permitted).",
            _ => "Currently disabled."
        };

        HotkeyInfo.Text = $"Start: {Host.StartKey ?? "unavailable"}. Stop: {Host.StopKey ?? "unavailable"}. " +
            "To change them, edit StartHotkey / StopHotkey in %APPDATA%\\BattleModeData\\settings.json, then restart the app.";

        _ready = true;
        UpdateValueLabels();
    }

    private void Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_ready) UpdateValueLabels();
    }

    private void UpdateValueLabels()
    {
        CountdownValue.Text = $"{(int)CountdownSlider.Value} s";
        VoiceValue.Text = $"{(int)VoiceSlider.Value}%";
        SfxValue.Text = $"{(int)SfxSlider.Value}%";
        MusicValue.Text = $"{(int)MusicSlider.Value}%";
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose your music file",
            Filter = "Audio files|*.mp3;*.wav;*.wma;*.m4a|All files|*.*"
        };
        if (dialog.ShowDialog(this) == true) MusicPathBox.Text = dialog.FileName;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var s = _settings.Clone();
        s.ActivationEnabled = ActivationBox.IsChecked == true;
        s.VoiceEnabled = VoiceBox.IsChecked == true;
        s.SoundEffectsEnabled = SfxBox.IsChecked == true;
        s.MusicEnabled = MusicBox.IsChecked == true;
        s.CountdownSeconds = (int)CountdownSlider.Value;
        s.VoiceVolume = VoiceSlider.Value / 100.0;
        s.SoundEffectsVolume = SfxSlider.Value / 100.0;
        s.MusicVolume = MusicSlider.Value / 100.0;
        s.MusicFilePath = MusicPathBox.Text.Trim();

        string? error = Host.ApplySettingsFromUi(s, StartupBox.IsChecked == true);
        if (error == null)
        {
            SavedText.Text = "Saved.";
        }
        else
        {
            SavedText.Text = "";
            MessageBox.Show(this, error, "BATTLE MODE", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void TestVoice_Click(object sender, RoutedEventArgs e) => Host.TestVoice(VoiceSlider.Value / 100.0);
    private void TestSfx_Click(object sender, RoutedEventArgs e) => Host.TestSfx(SfxSlider.Value / 100.0);
    private void TestMusic_Click(object sender, RoutedEventArgs e) => Host.TestMusic(MusicPathBox.Text.Trim(), MusicSlider.Value / 100.0);
    private void StopAudio_Click(object sender, RoutedEventArgs e) => Host.EmergencyStop("settings window");
}
