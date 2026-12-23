using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace BattleMode.Services;

public record DeviceLogin(string UserCode, string VerificationUrl, string DeviceCode, int Interval, DateTime Expires);

/// <summary>Menulis jadwal ke kalender Outlook "BINUSMAYA" lewat Microsoft Graph.</summary>
public sealed class OutlookSync
{
    private const string Authority = "https://login.microsoftonline.com/common/oauth2/v2.0/";
    private const string Graph = "https://graph.microsoft.com/v1.0/me";
    private const string Scope = "offline_access Calendars.ReadWrite";
    private const string TokenName = "outlook_refresh";

    private readonly HttpClient _http;
    private readonly string _clientId;
    private string _access = "";

    public OutlookSync(HttpClient http, string clientId) { _http = http; _clientId = clientId; }

    public static bool HasLogin => SecretStore.Load(TokenName) != null;

    private sealed class State
    {
        public string CalendarId { get; set; } = "";
        public Dictionary<string, Entry> Events { get; set; } = new();
    }
    private sealed class Entry
    {
        public string EventId { get; set; } = "";
        public string Hash { get; set; } = "";
        public DateTime StartUtc { get; set; }
    }
    private static string StatePath => Path.Combine(ConfigurationService.DataDirectory, "outlook_sync.json");

    private async Task<(bool Ok, JsonElement Json)> PostForm(string path, Dictionary<string, string> form)
    {
        using var res = await _http.PostAsync(Authority + path, new FormUrlEncodedContent(form));
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        return (res.IsSuccessStatusCode, doc.RootElement.Clone());
    }

    private static string Error(JsonElement e) =>
        e.TryGetProperty("error_description", out var d) ? d.GetString()!.Split('\n')[0] : "tidak diketahui";

    public async Task<DeviceLogin> StartLoginAsync()
    {
        var (ok, j) = await PostForm("devicecode", new() { ["client_id"] = _clientId, ["scope"] = Scope });
        if (!ok) throw new InvalidOperationException("Login Outlook ditolak: " + Error(j));
        return new DeviceLogin(j.GetProperty("user_code").GetString()!, j.GetProperty("verification_uri").GetString()!,
            j.GetProperty("device_code").GetString()!, j.GetProperty("interval").GetInt32(),
            DateTime.UtcNow.AddSeconds(j.GetProperty("expires_in").GetInt32()));
    }

    public async Task FinishLoginAsync(DeviceLogin login)
    {
        int wait = login.Interval;
        while (DateTime.UtcNow < login.Expires)
        {
            var (ok, j) = await PostForm("token", new() {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                ["client_id"] = _clientId, ["device_code"] = login.DeviceCode });
            if (ok) { Keep(j); return; }
            var code = j.GetProperty("error").GetString();
            if (code == "slow_down") wait += 5;
            else if (code != "authorization_pending") throw new InvalidOperationException("Login Outlook gagal: " + Error(j));
            await Task.Delay(TimeSpan.FromSeconds(wait));
        }
        throw new InvalidOperationException("Kode login Outlook kedaluwarsa. Coba lagi.");
    }

    private void Keep(JsonElement j)
    {
        _access = j.GetProperty("access_token").GetString()!;
        if (j.TryGetProperty("refresh_token", out var r)) SecretStore.Save(TokenName, r.GetString()!);
    }

    private async Task RefreshAsync()
    {
        var refresh = SecretStore.Load(TokenName) ?? throw new InvalidOperationException("Belum login Outlook.");
        var (ok, j) = await PostForm("token", new() {
            ["grant_type"] = "refresh_token", ["client_id"] = _clientId, ["refresh_token"] = refresh, ["scope"] = Scope });
        if (!ok)
        {
            SecretStore.Delete(TokenName);
            throw new InvalidOperationException("Login Outlook habis, klik Sync lagi untuk login ulang. " + Error(j));
        }
        Keep(j);
    }

    private async Task<(HttpStatusCode Status, JsonElement Json)> Call(HttpMethod method, string url, object? body = null)
    {
        for (int attempt = 1; ; attempt++)
        {
            using var req = new HttpRequestMessage(method, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _access);
            if (body != null) req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            using var res = await _http.SendAsync(req);
            // Graph membatasi kecepatan saat menulis banyak acara sekaligus: tunggu lalu ulangi.
            if (res.StatusCode == HttpStatusCode.TooManyRequests && attempt < 5)
            {
                await Task.Delay(res.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5 * attempt));
                continue;
            }
            var text = await res.Content.ReadAsStringAsync();
            if (!res.IsSuccessStatusCode && res.StatusCode != HttpStatusCode.NotFound)
                throw new HttpRequestException($"Outlook menolak ({(int)res.StatusCode} {GraphCode(text)}).");
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
            return (res.StatusCode, doc.RootElement.Clone());
        }
    }

    private static string GraphCode(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.GetProperty("error").GetProperty("code").GetString() ?? "";
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return ""; }
    }

    private static object Body(ClassSession s) => new
    {
        subject = s.Title,
        body = new { contentType = "text", content = s.Description },
        start = new { dateTime = s.StartUtc.ToString("yyyy-MM-dd'T'HH:mm:ss"), timeZone = "UTC" },
        end = new { dateTime = s.EndUtc.ToString("yyyy-MM-dd'T'HH:mm:ss"), timeZone = "UTC" },
        isReminderOn = true,
        reminderMinutesBeforeStart = 15,
    };

    private async Task<string> CalendarIdAsync()
    {
        var (_, list) = await Call(HttpMethod.Get, Graph + "/calendars?$filter=" + Uri.EscapeDataString("name eq 'BINUSMAYA'"));
        if (list.TryGetProperty("value", out var v) && v.GetArrayLength() > 0) return v[0].GetProperty("id").GetString()!;
        var (_, made) = await Call(HttpMethod.Post, Graph + "/calendars", new { name = "BINUSMAYA" });
        return made.GetProperty("id").GetString()!;
    }

    public async Task<string> AddTestEventAsync()
    {
        await RefreshAsync();
        var calendar = await CalendarIdAsync();
        var start = DateTime.UtcNow.Date.AddDays(1).AddHours(2); // besok 09.00 WIB
        var test = new ClassSession("test", start, start.AddMinutes(30), "BattleMode test event", "TEST", "-", 0, "", "");
        var (status, _) = await Call(HttpMethod.Post, $"{Graph}/calendars/{calendar}/events", Body(test));
        return status == HttpStatusCode.NotFound ? "Kalender BINUSMAYA tidak ditemukan."
            : "Berhasil. Cek Outlook: besok 09.00 ada \"BattleMode test event\" (hapus manual).";
    }

    /// <summary>Tambah yang baru, ubah yang berganti, hapus yang hilang (hanya yang belum mulai).</summary>
    public async Task<string> PushAsync(IReadOnlyList<ClassSession> sessions, bool complete = true)
    {
        await RefreshAsync();
        var state = File.Exists(StatePath) ? JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath)) ?? new State() : new State();
        var calendar = await CalendarIdAsync();
        if (calendar != state.CalendarId) state = new State { CalendarId = calendar }; // akun/kalender berbeda
        int added = 0, changed = 0, removed = 0;
        void SaveState() { Directory.CreateDirectory(ConfigurationService.DataDirectory); File.WriteAllText(StatePath, JsonSerializer.Serialize(state)); }

        foreach (var s in sessions)
        {
            var hash = $"{s.Title}|{s.Description}|{s.StartUtc:O}|{s.EndUtc:O}";
            if (state.Events.TryGetValue(s.Id, out var known))
            {
                if (known.Hash == hash) continue;
                var (status, _) = await Call(HttpMethod.Patch, $"{Graph}/events/{known.EventId}", Body(s));
                if (status != HttpStatusCode.NotFound)
                {
                    known.Hash = hash; known.StartUtc = s.StartUtc; changed++; SaveState();
                    continue;
                }
            }
            var (created, json) = await Call(HttpMethod.Post, $"{Graph}/calendars/{calendar}/events", Body(s));
            if (created == HttpStatusCode.NotFound) throw new HttpRequestException("Kalender BINUSMAYA tidak ditemukan.");
            state.Events[s.Id] = new Entry { EventId = json.GetProperty("id").GetString()!, Hash = hash, StartUtc = s.StartUtc };
            added++; SaveState(); // simpan tiap langkah supaya tidak dobel kalau terputus
        }

        var alive = sessions.Select(s => s.Id).ToHashSet();
        // Data tidak lengkap berarti API bermasalah, jadi tidak ada yang dihapus.
        foreach (var (id, e) in state.Events.Where(p => complete && !alive.Contains(p.Key) && p.Value.StartUtc > DateTime.UtcNow).ToList())
        {
            await Call(HttpMethod.Delete, $"{Graph}/events/{e.EventId}");
            state.Events.Remove(id); removed++; SaveState();
        }
        SaveState();
        return $"Outlook: {added} baru, {changed} diubah, {removed} dihapus.";
    }
}
