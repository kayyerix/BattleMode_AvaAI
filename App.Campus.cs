using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using BattleMode.Services;
using BattleMode.Views;

namespace BattleMode;

/// <summary>Menu tray untuk BINUSMAYA dan Outlook.</summary>
public partial class App
{
    private BinusLoginWindow? _binusLogin;

    private void AddCampusMenu(System.Windows.Forms.ContextMenuStrip menu)
    {
        Jarvis.Control = JarvisControl;
        menu.Items.Add("Login BINUSMAYA", null, (_, _) => LoginBinus());
        menu.Items.Add("Sync BINUSMAYA sekarang", null, (_, _) => SyncCampus());
        menu.Items.Add("Hubungkan Outlook", null, (_, _) => ConnectOutlook());
        menu.Items.Add("Tes Outlook", null, (_, _) => TestOutlook());
        menu.Items.Add("Ekspor jadwal (.ics)", null, (_, _) => ExportIcs());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
    }

    private string JarvisControl(string action, int minutes)
    {
        switch (action)
        {
            case "play_pause": PlayPause(); break;
            case "next": ChangeSong(true); break;
            case "previous": ChangeSong(false); break;
            case "stop": Audio.StopAll(); break;
            case "focus":
                if (!Audio.IsMusicPlaying) PlayPause();
                _ = EndFocusAsync(minutes, ++_focusRun);
                return $"Focus mode started for {minutes} minutes.";
            default: return "Unknown action.";
        }
        return "Done.";
    }

    private int _focusRun;

    private async System.Threading.Tasks.Task EndFocusAsync(int minutes, int run)
    {
        await System.Threading.Tasks.Task.Delay(TimeSpan.FromMinutes(minutes));
        if (run != _focusRun) return;
        Audio.StopAll();
        Notify($"{minutes} minutes of focus are done. Take a break.");
    }

    private void LoginBinus()
    {
        if (_binusLogin != null) { _binusLogin.Activate(); return; }
        var window = new BinusLoginWindow();
        window.Closed += (_, _) =>
        {
            _binusLogin = null;
            if (window.Captured) SyncCampus();
        };
        _binusLogin = window;
        window.Show();
    }

    private async void SyncCampus()
    {
        try
        {
            if (!CampusSync.HasSession) { LoginBinus(); return; }
            Notify(await CampusSync.RunAsync(Notify));
            RefreshWidgets();
        }
        catch (Exception ex)
        {
            Logger.Warn("Campus sync failed: " + ex.Message);
            Notify(ex.Message);
        }
    }

    private async void ConnectOutlook()
    {
        try
        {
            var outlook = CampusSync.Outlook();
            if (outlook == null)
            {
                Notify("Isi OUTLOOK_CLIENT_ID dulu (lihat shortcut.txt).");
                return;
            }
            var login = await outlook.StartLoginAsync();
            Clipboard.SetText(login.UserCode);
            Process.Start(new ProcessStartInfo(login.VerificationUrl) { UseShellExecute = true });
            MessageBox.Show($"Tempel kode ini di browser: {login.UserCode}\n(sudah disalin)\n\nSetelah selesai login, klik OK.", "Hubungkan Outlook");
            await outlook.FinishLoginAsync(login);
            Notify("Outlook terhubung.");
            SyncCampus();
        }
        catch (Exception ex)
        {
            Logger.Warn("Outlook login failed: " + ex.Message);
            MessageBox.Show(ex.Message, "Hubungkan Outlook");
        }
    }

    private async void TestOutlook()
    {
        try { MessageBox.Show(await CampusSync.TestOutlookAsync(), "Tes Outlook"); }
        catch (Exception ex)
        {
            Logger.Warn("Campus Outlook test failed: " + ex.Message);
            MessageBox.Show(ex.Message, "Tes Outlook");
        }
    }

    private void ExportIcs()
    {
        try
        {
            if (!File.Exists(CampusSync.IcsPath)) { Notify("Belum ada jadwal. Jalankan Sync BINUSMAYA dulu."); return; }
            var target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "jadwal-binusmaya.ics");
            File.Copy(CampusSync.IcsPath, target, true);
            Notify("Tersimpan di Desktop: jadwal-binusmaya.ics");
        }
        catch (Exception ex) { Notify("Ekspor gagal: " + ex.Message); }
    }
}
