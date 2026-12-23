using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using BattleMode.Models;
using BattleMode.Services;
using BattleMode.Views;

namespace BattleMode;

/// <summary>
/// Application host: single instance, system tray, hotkey lifetime and activation orchestration.
/// Command line:  (none) open settings | --startup (logon launch) | --activate (run now)
///                --enable-startup | --disable-startup (used by the PowerShell scripts)
/// </summary>
public partial class App : Application
{
    private const string MutexName = @"Local\BattleModeApp.SingleInstance.v1";
    private const string ShowEventName = @"Local\BattleModeApp.ShowSettings.v1";

    private readonly ConfigurationService _config = new();
    private readonly GlobalHotkeyService _hotkey = new();
    private Mutex? _mutex;
    private bool _ownsMutex;
    private EventWaitHandle? _showEvent;
    private EventWaitHandle? _runEvent;
    private const string RunEventName = @"Local\BattleModeApp.Activate.v1";
    public string? StartKey { get; private set; }
    public string? StopKey { get; private set; }
    private System.Windows.Forms.NotifyIcon? _tray;
    private System.Windows.Forms.ToolStripMenuItem? _startupItem;
    private System.Windows.Forms.ToolStripMenuItem? _activationItem;
    private MainWindow? _overlay;
    private PlayerWindow? _player;
    private ReportWindow? _report;

    /// <summary>Widget dibuat sekali dan tetap standby; Ctrl+Alt+R hanya menampilkan / menyembunyikan.</summary>
    private ReportWindow Report()
    {
        if (_report != null && !_report.Shown && _report.Area != SystemParameters.WorkArea)
        {
            _report.Destroy(); // resolusi / monitor / taskbar berubah
            _report = null;
        }
        return _report ??= new ReportWindow();
    }

    private void ShowReport(bool speak)
    {
        var w = Report();
        if (!w.Shown) w.Open(speak);
    }

    private async Task PrepareAsync(bool waitForDesktop)
    {
        AvaVoice.Warm();
        if (waitForDesktop) await WaitForDesktopAsync(); // supaya posisi widget tidak meleset
        if (!_exiting && _report == null) Report().Prewarm();
    }

    private void RefreshWidgets() => _ = _report?.RefreshAsync(TimeSpan.FromMinutes(60));

    private DateTime? _lockedAt;

    /// <summary>Greets after a lock of 10 minutes or more, unless an event is running.</summary>
    private void OnSession(object sender, Microsoft.Win32.SessionSwitchEventArgs e)
    {
        if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionLock) { _lockedAt = DateTime.Now; return; }
        if (e.Reason != Microsoft.Win32.SessionSwitchReason.SessionUnlock) return;
        if (_lockedAt == null || DateTime.Now - _lockedAt < TimeSpan.FromMinutes(10)) return;
        Dispatcher.BeginInvoke((Action)(async () =>
        {
            var items = (await Hub.AgendaAsync()).Items;
            var busy = items.Exists(i => i.Start <= DateTime.Now.AddMinutes(5) && i.End > DateTime.Now && i.End - i.Start < TimeSpan.FromDays(1));
            if (_overlay != null) return;
            _report?.Dismiss();
            ShowReport(!busy);
        }));
    }

    private async void StartReminders()
    {
        var reminded = new System.Collections.Generic.HashSet<Item>();
        var items = new System.Collections.Generic.List<Item>();
        for (int minute = 0; !_exiting; minute++)
        {
            // BINUSMAYA jarang berubah: ambil ulang tiap 12 jam selama token masih berlaku.
            if (minute % 30 == 0 && CampusSync.HasSession && CampusSync.AutoSyncDue)
            {
                try { await CampusSync.RunAsync(); RefreshWidgets(); }
                catch (Exception ex) { Logger.Warn("Auto sync failed: " + ex.Message); if (ex is BinusLoginRequiredException) Notify(ex.Message); }
            }
            // Cek pengingat tiap 15 menit dari salinan lokal; kalender online diunduh paling sering tiap 60 menit.
            if (minute % 15 == 0) items = (await Hub.AgendaAsync(TimeSpan.FromMinutes(60))).Items;
            if (minute % 15 == 0) // rekam kalimat tetap dan pengingat hari ini selagi online
                AvaVoice.Prefetch(Lines.Intro.Concat(new[] { Lines.Stop, Lines.Offline })
                    .Concat(items.Where(i => i.Start > DateTime.Now && i.Start < DateTime.Now.AddDays(1)).Take(5).Select(i => Lines.Reminder(i.Title, i.Start))).ToArray());
            foreach (var i in items)
                if (i.Start > DateTime.Now && i.Start - DateTime.Now <= TimeSpan.FromMinutes(10) && reminded.Add(i))
                {
                    Notify($"{i.Start:HH:mm} {i.Title}");
                    if (_overlay == null) Report().Announce(Lines.Reminder(i.Title, i.Start));
                }
            await Task.Delay(TimeSpan.FromMinutes(1));
        }
    }

    private void ToggleReport() { if (_report is { Shown: true }) _report.Dismiss(); else ShowReport(false); }
    private SettingsWindow? _settingsWindow;
    private bool _activationRunning;
    private volatile bool _exiting;

    public AppSettings Settings { get; private set; } = new();
    public AudioService Audio { get; } = new();

    private static bool HasArg(string[] args, string name) =>
        args.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));

    // ------------------------------------------------------------------ startup / exit

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, ex) =>
        {
            Logger.Error("Unhandled UI exception.", ex.Exception);
            ex.Handled = true;
            if (_overlay != null) EmergencyStop("unhandled error"); // never leave a fullscreen overlay stuck
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) =>
            Logger.Error("Fatal exception.", ex.ExceptionObject as Exception);

        string[] args = e.Args;

        // Maintenance commands used by the PowerShell scripts (no UI, no single-instance check).
        if (HasArg(args, "--enable-startup")) { Shutdown(RunStartupCommand(true)); return; }
        if (HasArg(args, "--disable-startup")) { Shutdown(RunStartupCommand(false)); return; }

        // Single instance.
        _mutex = new Mutex(true, MutexName, out bool createdNew);
        _ownsMutex = createdNew;
        if (!createdNew)
        {
            Logger.Info("Another instance is already running; exiting.");
            if (!HasArg(args, "--startup"))
            {
                try { EventWaitHandle.OpenExisting(HasArg(args, "--activate") ? RunEventName : ShowEventName).Set(); }
                catch (Exception ex) { Logger.Warn("Could not signal the running instance: " + ex.Message); }
            }
            Shutdown(0);
            return;
        }

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        _runEvent = new EventWaitHandle(false, EventResetMode.AutoReset, RunEventName);
        var listener = new Thread(() =>
        {
            while (!_exiting)
            {
                int signal = WaitHandle.WaitAny(new WaitHandle[] { _showEvent, _runEvent });
                if (_exiting) break;
                if (signal == 0) Dispatcher.BeginInvoke((Action)ShowSettings);
                else Dispatcher.BeginInvoke((Action)(() => _ = StartActivationAsync(false)));
            }
        }) { IsBackground = true, Name = "BattleMode.ShowSettingsListener" };
        listener.Start();

        Settings = _config.Load();
        Audio.DuckLevel = Settings.MusicDuckLevel;
        BuildTray();
        BindHotkeys();
        _hotkey.Bind("Ctrl+Alt+R", ToggleReport);
        _hotkey.Bind("Ctrl+Alt+J", () => _ = Report().TalkAsync());
        _ = PrepareAsync(HasArg(args, "--startup"));
        StartReminders();
        Microsoft.Win32.SystemEvents.SessionSwitch += OnSession;
        if (Hub.EnsureEnv()) Process.Start("notepad.exe", $"\"{Hub.EnvPath}\"");
        if (_config.LoadWarning != null) Notify(_config.LoadWarning);

        if (HasArg(args, "--startup"))
        {
            if (Settings.ActivationEnabled) _ = StartActivationAsync(true);
            else Logger.Info("Logon launch: activation sequence is disabled in settings.");
        }
        else if (HasArg(args, "--activate"))
        {
            _ = StartActivationAsync(false);
        }
        else if (!HasArg(args, "--startup-idle"))
        {
            ShowSettings();
        }
    }

    private string? BindFirst(Action action, params string[] combos) =>
        combos.FirstOrDefault(c => _hotkey.Bind(c, action));

    private void BindHotkeys()
    {
        Action stop = () => EmergencyStop("hotkey");
        StopKey = BindFirst(stop, Settings.StopHotkey, "Ctrl+Alt+X", "Ctrl+Shift+F12");
        StartKey = BindFirst(() => _ = StartActivationAsync(false), Settings.StartHotkey, "Ctrl+Alt+B", "Ctrl+Shift+F11");
        _hotkey.Bind("Win+Back", stop); // old shortcut, kept as a bonus when Windows allows it
        if (BindFirst(ToggleWidget, "Ctrl+Alt+M", "Ctrl+Shift+F8") == null) Notify("Widget shortcut unavailable. Use the tray menu.");
        if (BindFirst(() => ChangeSong(true), "Ctrl+Alt+N", "Ctrl+Shift+F10") == null) Notify("Next-song shortcut unavailable. Use the tray menu.");
        if (BindFirst(() => ChangeSong(false), "Ctrl+Alt+P", "Ctrl+Shift+F9") == null) Notify("Previous-song shortcut unavailable. Use the tray menu.");
        if (BindFirst(PlayPause, "Ctrl+Alt+Space", "Ctrl+Shift+F7") == null) Notify("Pause shortcut unavailable.");
        if (StopKey != Settings.StopHotkey || StartKey != Settings.StartHotkey)
            Notify($"Shortcut changed or unavailable. Start: {StartKey ?? "none"}, stop: {StopKey ?? "none"}.");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _exiting = true;
        Microsoft.Win32.SystemEvents.SessionSwitch -= OnSession;
        _showEvent?.Set(); // wakes the listener thread so it can end

        _overlay?.Abort();
        _report?.Destroy();
        AvaVoice.Shutdown();
        Audio.Dispose();
        _hotkey.Dispose();
        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        if (_ownsMutex) _mutex?.ReleaseMutex();
        _mutex?.Dispose();
        base.OnExit(e);
    }

    private static int RunStartupCommand(bool enable)
    {
        try
        {
            int result = 0;
            if (enable) result = StartupService.Enable() == StartupMode.TaskScheduler ? 0 : 2;
            else StartupService.Disable();

            var cfg = new ConfigurationService();
            var s = cfg.Load();
            s.AutomaticStartup = StartupService.GetMode() != StartupMode.None;
            cfg.Save(s);
            return result;
        }
        catch (Exception ex)
        {
            Logger.Error("Startup command failed.", ex);
            return 1;
        }
    }

    // ------------------------------------------------------------------ activation

    private static async Task WaitForDesktopAsync()
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(90))
        {
            if (Process.GetProcessesByName("explorer").Length > 0) break;
            await Task.Delay(100);
        }
        await Task.Delay(300); // brief pause so the shell can draw the desktop
        Logger.Info($"Desktop ready after {clock.Elapsed.TotalSeconds:F1}s.");
    }

    public async Task StartActivationAsync(bool waitForDesktop)
    {
        if (_activationRunning)
        {
            Logger.Info("Activation already running; request ignored.");
            return;
        }
        _activationRunning = true;

        try
        {
            if (waitForDesktop) await WaitForDesktopAsync();
            if (_exiting) return;

            _player?.Close();
            _report?.StopVoice();
            _report?.Dismiss();
            Audio.StopAll();
            string? warning = StopKey == null ? "Stop shortcut unavailable. Use the stop button." : null;

            var window = new MainWindow(Settings.Clone(), Audio, StopKey ?? "Esc", warning);
            window.EmergencyRequested += (_, _) => EmergencyStop("on-screen control");
            window.Preparing += (_, _) => { ShowPlayer(reveal: false); Report(); };
            window.Completed += async (_, _) =>
            {
                ShowPlayer();
                var stops = _stops;
                await Task.Delay(Views.Hud.Ms(220)); // player dulu, widget menyusul
                if (stops == _stops && !_exiting) ShowReport(true);
            };
            window.Closed += (_, _) =>
            {
                if (!ReferenceEquals(_overlay, window)) return;
                _overlay = null;
                _activationRunning = false;
            };
            _overlay = window;
            window.Show();
            window.Activate();
        }
        catch (Exception ex)
        {
            Logger.Error("Activation could not start.", ex);
            _overlay = null;
            _activationRunning = false;
            Notify("Activation could not start: " + ex.Message);
        }
    }

    /// <summary>
    /// Stops everything BATTLE MODE is doing and returns to the desktop.
    /// It does NOT shut down, restart or log out Windows and does not touch any other application.
    /// </summary>
    public void EmergencyStop(string source)
    {
        Logger.Info($"Emergency stop requested ({source}).");
        var overlay = _overlay;
        _stops++;
        bool busy = _activationRunning || Audio.IsMusicPlaying;
        _overlay = null;
        _activationRunning = false;

        _report?.StopVoice();
        _report?.Dismiss();
        overlay?.StandDown();   // cancels the countdown at once, then folds the window away
        _player?.Dismiss();     // player tidak muncul kosong
        Audio.StopAll();        // voice, sound effects and music
        if (_exiting) return;
        Views.StopToast.Show(overlay != null ? Views.Hud.Ms(260) : 0);
        _ = AvaVoice.SpeakAsync(Lines.Stop);
    }

    private void ToggleWidget()
    {
        if (_report is { Shown: true }) { _report.Dismiss(); _player?.Dismiss(); return; }
        if (_overlay != null) { _overlay.Abort(); ShowPlayer(); return; } // skip the intro
        if (_player != null) _player.Dismiss();
        else ShowPlayer();
    }

    private int _stops;

    private void ShowPlayer(bool reveal = true)
    {
        if (_player != null) { if (reveal) _player.Reveal(); return; }
        var window = new PlayerWindow(Audio, () => ChangeSong(false), PlayPause, () => ChangeSong(true),
            () => EmergencyStop("player"), ChangeVolume);
        window.Closed += (_, _) => _player = null;
        _player = window;
        window.Show();
        if (reveal) window.Reveal();
    }

    private void PlayPause()
    {
        if (!Audio.TogglePause(Settings.MusicVolume))
            Audio.PlayMusic(Settings.MusicFilePath, Settings.MusicVolume, 1.5);
    }

    private void ChangeVolume(double step)
    {
        Audio.ChangeVolume(step);
        if (Audio.IsMusicPlaying) Settings.MusicVolume = Audio.Volume; // next songs keep this volume
    }

    private void ChangeSong(bool next)
    {
        bool ok = next ? Audio.NextSong(Settings.MusicVolume) : Audio.PreviousSong(Settings.MusicVolume);
        // nothing played yet: start with the configured song
        if (!ok && !Audio.IsMusicPlaying) Audio.PlayMusic(Settings.MusicFilePath, Settings.MusicVolume, 1.5);
    }

    // ------------------------------------------------------------------ settings

    public void ShowSettings()
    {
        if (_settingsWindow != null)
        {
            if (_settingsWindow.WindowState == WindowState.Minimized) _settingsWindow.WindowState = WindowState.Normal;
            _settingsWindow.Activate();
            return;
        }
        var window = new SettingsWindow(Settings.Clone());
        window.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow = window;
        window.Show();
        window.Activate();
    }

    /// <returns>null on success, otherwise a message to show the user.</returns>
    public string? ApplySettingsFromUi(AppSettings updated, bool wantStartup)
    {
        updated.Normalize();
        string? problem = null;

        try
        {
            var mode = StartupService.GetMode();
            if (wantStartup && mode == StartupMode.None) StartupService.Enable();
            else if (!wantStartup && mode != StartupMode.None) StartupService.Disable();
        }
        catch (Exception ex)
        {
            Logger.Error("Changing automatic startup failed.", ex);
            problem = "Automatic startup could not be changed: " + ex.Message;
        }

        updated.AutomaticStartup = StartupService.GetMode() != StartupMode.None;
        Settings = updated;
        try { _config.Save(Settings); }
        catch (Exception ex)
        {
            Logger.Error("Saving settings failed.", ex);
            problem = (problem == null ? "" : problem + "\n") + "Settings could not be saved: " + ex.Message;
        }

        RefreshTrayChecks();
        return problem;
    }

    private void SaveSettingsQuietly()
    {
        try { _config.Save(Settings); }
        catch (Exception ex)
        {
            Logger.Error("Saving settings failed.", ex);
            Notify("Settings could not be saved: " + ex.Message);
        }
    }

    // ------------------------------------------------------------------ tests (also used by the tray)

    public async void TestVoice(double volume)
    {
        try
        {
            Audio.StopAll();
            var length = await Audio.PrepareVoiceAsync(CancellationToken.None);
            if (length == null)
            {
                Notify("Voice file not found or unplayable. Offline voice arrives in the next stage.");
                return;
            }
            Audio.PlayVoice(volume);
        }
        catch (Exception ex)
        {
            Logger.Error("Voice test failed.", ex);
            Notify("Voice test failed: " + ex.Message);
        }
    }

    public async void TestSfx(double volume)
    {
        try
        {
            Audio.StopAll();
            Audio.PlaySfx(Sfx.Startup, volume);
            await Task.Delay(1500);
            Audio.PlaySfx(Sfx.Tick, volume);
            await Task.Delay(900);
            Audio.PlaySfx(Sfx.CountdownComplete, volume);
            await Task.Delay(1200);
            Audio.PlaySfx(Sfx.Activated, volume);
        }
        catch (Exception ex)
        {
            Logger.Error("Sound effect test failed.", ex);
            Notify("Sound effect test failed: " + ex.Message);
        }
    }

    public void TestMusic(string path, double volume)
    {
        Audio.StopAll();

        var result = Audio.PlayMusic(path, volume, 1.5);
        switch (result)
        {
            case MusicResult.Started:
                Notify($"Music playing. Stop: {StopKey ?? "tray > Stop all audio"}.");
                break;
            case MusicResult.FileMissing:
                Notify("Music file not found: " + AudioService.ResolveMusicPath(path));
                break;
            default:
                Notify("Music could not be played. See battlemode.log.");
                break;
        }
    }

    // ------------------------------------------------------------------ tray

    private void BuildTray()
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Open BATTLE MODE settings", null, (_, _) => ShowSettings());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        AddCampusMenu(menu);

        _startupItem = new System.Windows.Forms.ToolStripMenuItem("Start automatically at logon");
        _startupItem.Click += (_, _) => ToggleStartup();
        menu.Items.Add(_startupItem);

        _activationItem = new System.Windows.Forms.ToolStripMenuItem("Activation sequence enabled");
        _activationItem.Click += (_, _) =>
        {
            Settings.ActivationEnabled = !Settings.ActivationEnabled;
            SaveSettingsQuietly();
            RefreshTrayChecks();
        };
        menu.Items.Add(_activationItem);

        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Run activation sequence now", null, (_, _) => _ = StartActivationAsync(false));
        menu.Items.Add("Test voice", null, (_, _) => TestVoice(Settings.VoiceVolume));
        menu.Items.Add("Test sound effects", null, (_, _) => TestSfx(Settings.SoundEffectsVolume));
        menu.Items.Add("Test music", null, (_, _) => TestMusic(Settings.MusicFilePath, Settings.MusicVolume));
        menu.Items.Add("Show / hide now playing", null, (_, _) => ToggleWidget());
        menu.Items.Add("Next song", null, (_, _) => ChangeSong(true));
        menu.Items.Add("Previous song", null, (_, _) => ChangeSong(false));
        menu.Items.Add("Stop all audio", null, (_, _) => EmergencyStop("tray"));
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Shutdown());
        menu.Opening += (_, _) => RefreshTrayChecks();

        System.Drawing.Icon icon;
        try { icon = new System.Drawing.Icon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "icon.ico")); }
        catch (Exception ex)
        {
            Logger.Warn("Tray icon file could not be loaded: " + ex.Message);
            icon = System.Drawing.SystemIcons.Application;
        }

        _tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = icon,
            Text = "BATTLE MODE",
            ContextMenuStrip = menu,
            Visible = true
        };
        _tray.DoubleClick += (_, _) => ShowSettings();
    }

    private void RefreshTrayChecks()
    {
        if (_startupItem != null) _startupItem.Checked = StartupService.GetMode() != StartupMode.None;
        if (_activationItem != null) _activationItem.Checked = Settings.ActivationEnabled;
    }

    private void ToggleStartup()
    {
        try
        {
            if (StartupService.GetMode() == StartupMode.None)
            {
                var mode = StartupService.Enable();
                Notify(mode == StartupMode.TaskScheduler ? "Automatic startup enabled." : "Automatic startup enabled (registry fallback).");
            }
            else
            {
                StartupService.Disable();
                Notify("Automatic startup disabled.");
            }
            Settings.AutomaticStartup = StartupService.GetMode() != StartupMode.None;
            SaveSettingsQuietly();
        }
        catch (Exception ex)
        {
            Logger.Error("Toggling startup failed.", ex);
            Notify("Could not change automatic startup: " + ex.Message);
        }
        RefreshTrayChecks();
    }

    private void Notify(string message) =>
        _tray?.ShowBalloonTip(4000, "BATTLE MODE", message, System.Windows.Forms.ToolTipIcon.Info);
}
