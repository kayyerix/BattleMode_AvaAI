using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace BattleMode.Services;

/// <summary>"API" project: BINUSMAYA -> cache .ics (dibaca widget agenda) -> Outlook.</summary>
public static class CampusSync
{
    private const string SessionName = "binus_session";
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All })
        { Timeout = TimeSpan.FromSeconds(30) };
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static string IcsPath => Path.Combine(ConfigurationService.DataDirectory, "BINUSMAYA.ics");
    private static string StampPath => Path.Combine(ConfigurationService.DataDirectory, "binus_last_sync.txt");

    /// <summary>Sync otomatis cukup tiap 12 jam, juga setelah aplikasi dibuka ulang.</summary>
    public static bool AutoSyncDue =>
        !File.Exists(StampPath) || DateTime.UtcNow - File.GetLastWriteTimeUtc(StampPath) >= TimeSpan.FromHours(12);

    public static bool HasSession => SecretStore.Load(SessionName) != null;

    public static void SaveSession(Dictionary<string, string> headers) =>
        SecretStore.Save(SessionName, JsonSerializer.Serialize(headers));

    public static OutlookSync? Outlook()
    {
        var id = Hub.Env("OUTLOOK_CLIENT_ID");
        return id == "" ? null : new OutlookSync(Http, id);
    }

    /// <summary>Buat satu acara percobaan di kalender Outlook "BINUSMAYA".</summary>
    public static async Task<string> TestOutlookAsync()
    {
        var outlook = Outlook();
        if (outlook == null) return "Isi OUTLOOK_CLIENT_ID dulu (lihat shortcut.txt).";
        if (!OutlookSync.HasLogin) return "Klik Hubungkan Outlook dulu.";
        await Gate.WaitAsync();
        try { return await outlook.AddTestEventAsync(); }
        finally { Gate.Release(); }
    }

    /// <param name="progress">Pemberitahuan ke user selama sync berjalan (boleh kosong).</param>
    public static async Task<string> RunAsync(Action<string>? progress = null)
    {
        if (Gate.CurrentCount == 0) progress?.Invoke("Sync lain masih berjalan, tunggu sebentar…");
        await Gate.WaitAsync();
        var clock = Stopwatch.StartNew();
        try
        {
            var saved = SecretStore.Load(SessionName) ?? throw new BinusLoginRequiredException();
            var headers = JsonSerializer.Deserialize<Dictionary<string, string>>(saved)!;
            Logger.Info("BINUS sync mulai. Header: " + string.Join(",", headers.Keys));
            progress?.Invoke("Mengambil jadwal BINUSMAYA…");
            FetchResult fetched;
            try { fetched = await new BinusMayaClient(Http, headers).GetSessionsAsync(DateTime.UtcNow, Logger.Info); }
            catch (BinusLoginRequiredException) { SecretStore.Delete(SessionName); throw; }
            Logger.Info($"BINUS sync selesai {clock.Elapsed.TotalSeconds:F0} dtk: {fetched.Stats}");

            var sessions = fetched.Sessions;
            // Kosong dianggap benar hanya kalau semua permintaan berhasil dan daftar sesinya memang terbaca.
            bool confirmedEmpty = fetched.Complete && fetched.Listed > 0 && fetched.NoTime == 0;
            if (sessions.Count == 0 && !confirmedEmpty)
                return $"BINUSMAYA: jadwal tidak bisa dipastikan. Jadwal lama dipertahankan.\n{fetched.Stats}";
            Directory.CreateDirectory(ConfigurationService.DataDirectory);
            File.WriteAllText(IcsPath, BinusMayaClient.ToIcs(sessions));
            var message = sessions.Count == 0 ? "BINUSMAYA: tidak ada jadwal mendatang." : $"BINUSMAYA: {sessions.Count} pertemuan tersimpan.";
            // Sync tidak lengkap dicoba lagi sekitar 2 jam kemudian, bukan terus-menerus.
            File.WriteAllText(StampPath, "ok");
            if (!fetched.Complete) File.SetLastWriteTimeUtc(StampPath, DateTime.UtcNow.AddHours(-10));
            if (!fetched.Complete) message += $" ({fetched.Failed} permintaan gagal, sync lagi nanti)";

            var outlook = Outlook();
            if (outlook != null && OutlookSync.HasLogin)
            {
                try { message += " " + await outlook.PushAsync(sessions, fetched.Complete); }
                catch (Exception ex)
                {
                    Logger.Warn("Campus Outlook sync failed: " + ex.Message);
                    message += " Outlook gagal: " + ex.Message;
                }
            }
            else message += " Outlook belum terhubung.";
            Logger.Info("BINUS " + message);
            return message;
        }
        finally { Gate.Release(); }
    }
}
