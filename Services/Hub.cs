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
using Ical.Net;
using Ical.Net.CalendarComponents;

namespace BattleMode.Services;

public record Item(DateTime Start, DateTime End, string Title, string Source);

/// <summary>Calendar, weather and AI. Keys and links live in battlemode.env on this PC only.</summary>
public static class Hub
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All })
        { Timeout = TimeSpan.FromSeconds(12) };

    /// <summary>Satu koneksi untuk suara dan chat, supaya tidak perlu sambung ulang tiap pertanyaan.</summary>
    internal static readonly HttpClient Groq = new(new SocketsHttpHandler { PooledConnectionIdleTimeout = TimeSpan.FromMinutes(5) })
        { Timeout = TimeSpan.FromSeconds(30) };

    private static DateTime _warmed;
    private static readonly System.Threading.SemaphoreSlim AgendaGate = new(1, 1);
    private record Weather(DateTime At, string City, double Lat, double Lon, string Text, bool Rain);
    private static string WeatherPath => Path.Combine(ConfigurationService.DataDirectory, "weather.json");

    /// <summary>Buka koneksi ke Groq selagi user masih bicara.</summary>
    public static async Task WarmUpGroqAsync()
    {
        var key = Env("GROQ_API_KEY");
        if (key == "" || DateTime.UtcNow - _warmed < TimeSpan.FromMinutes(4)) return;
        _warmed = DateTime.UtcNow;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Head, "https://api.groq.com/openai/v1/models");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var res = await Groq.SendAsync(req);
        }
        catch (Exception ex) { Logger.Warn("Groq warm-up failed: " + ex.GetType().Name); }
    }
    public static string EnvPath => Path.Combine(ConfigurationService.DataDirectory, "battlemode.env");

    public static bool EnsureEnv()
    {
        if (File.Exists(EnvPath)) return false;
        Directory.CreateDirectory(ConfigurationService.DataDirectory);
        File.WriteAllText(EnvPath, "# Isi setelah tanda =, simpan (Ctrl+S)\nGROQ_API_KEY=\nGROQ_MODEL=openai/gpt-oss-20b\nOUTLOOK_ICS=\nOUTLOOK_CLIENT_ID=\nGOOGLE_ICS=\nCITY=Jakarta\n");
        return true;
    }

    internal static string Env(string key)
    {
        EnsureEnv();
        var line = File.ReadAllLines(EnvPath).FirstOrDefault(l => l.StartsWith(key + "="));
        return line?[(key.Length + 1)..].Trim().Trim('"') ?? "";
    }

    /// <param name="maxAge">Umur maksimal salinan kalender online sebelum diunduh ulang (bawaan 5 menit).</param>
    public static async Task<(List<Item> Items, string? Problem)> AgendaAsync(TimeSpan? maxAge = null)
    {
        // TimeSpan.MaxValue = salinan lokal saja, tidak ikut antre di belakang unduhan.
        bool local = maxAge == TimeSpan.MaxValue;
        if (!local) await AgendaGate.WaitAsync();
        try { return await Task.Run(() => ReadAgendaAsync(maxAge)); }
        finally { if (!local) AgendaGate.Release(); }
    }

    private static async Task<(List<Item> Items, string? Problem)> ReadAgendaAsync(TimeSpan? maxAge)
    {
        var items = new List<Item>();
        var problems = new List<string>();
        bool any = false;
        foreach (var (key, label) in new[] { ("OUTLOOK_ICS", "KAMPUS"), ("GOOGLE_ICS", "PRIBADI") })
        {
            var url = Env(key).Replace("webcal://", "https://");
            if (url == "") continue;
            any = true;
            var cache = Path.Combine(ConfigurationService.DataDirectory, label + ".ics");
            try
            {
                string text;
                try
                {
                    // Salinan di disk dipakai selama masih baru, juga setelah aplikasi dibuka ulang.
                    var stamp = cache + ".url";
                    bool fresh = File.Exists(cache) && File.Exists(stamp) && File.ReadAllText(stamp) == Fingerprint(url)
                        && DateTime.UtcNow - File.GetLastWriteTimeUtc(cache) < (maxAge ?? TimeSpan.FromMinutes(5));
                    if (fresh) text = File.ReadAllText(cache);
                    else
                    {
                        text = await Http.GetStringAsync(url);
                        File.WriteAllText(cache + ".tmp", text);
                        File.Move(cache + ".tmp", cache, true); // pembaca tidak melihat file setengah jadi
                        File.WriteAllText(stamp, Fingerprint(url));
                    }
                }
                catch when (File.Exists(cache)) { text = File.ReadAllText(cache); problems.Add(Name(label) + ": old data (offline)"); }
                var cal = Calendar.Load(text);
                foreach (var o in cal.GetOccurrences(DateTime.Today, DateTime.Today.AddDays(8)))
                {
                    if (o.Source is not CalendarEvent e || string.Equals(e.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase)) continue;
                    var start = e.IsAllDay ? o.Period.StartTime.Value.Date : o.Period.StartTime.AsUtc.ToLocalTime();
                    var end = start + (e.IsAllDay ? TimeSpan.FromDays(1) : e.DtEnd != null ? e.DtEnd.AsUtc - e.DtStart.AsUtc : TimeSpan.FromHours(1));
                    if (end > DateTime.Now) items.Add(new Item(start, end, e.Summary ?? "(no title)", label));
                }
            }
            catch (Exception ex) { Logger.Warn($"Calendar {label} failed: {ex.GetType().Name}"); problems.Add(Name(label) + ": could not be read, check the link"); }
        }
        if (File.Exists(CampusSync.IcsPath))
        {
            any = true;
            try
            {
                var cal = Calendar.Load(File.ReadAllText(CampusSync.IcsPath));
                foreach (var o in cal.GetOccurrences(DateTime.Today, DateTime.Today.AddDays(8)))
                {
                    if (o.Source is not CalendarEvent e) continue;
                    var start = e.DtStart.AsUtc.ToLocalTime();
                    var end = e.DtEnd.AsUtc.ToLocalTime();
                    // Acara yang sama bisa juga datang dari kalender Outlook.
                    if (end > DateTime.Now && !items.Any(i => i.Start == start && i.Title == e.Summary))
                        items.Add(new Item(start, end, e.Summary, "KAMPUS"));
                }
            }
            catch (Exception ex) { Logger.Warn("BINUSMAYA cache failed: " + ex.GetType().Name); problems.Add("BINUSMAYA: cache is broken, sync again"); }
        }
        foreach (var t in Jarvis.Tasks())
            if (t.Due > DateTime.Now && t.Due < DateTime.Today.AddDays(8))
                items.Add(new Item(t.Due, t.Due.AddMinutes(30), "Task: " + t.Title, "PRIBADI"));
        if (!any) problems.Add("No calendar link yet (see shortcut.txt)");
        return (items.OrderBy(i => i.Start).ToList(), problems.Count == 0 ? null : string.Join("\n", problems));
    }

    private static string Fingerprint(string url) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(url)));

    private static string Name(string label) => label == "KAMPUS" ? "Campus" : "Personal";

    private static Weather? SavedWeather()
    {
        try
        {
            var saved = File.Exists(WeatherPath) ? JsonSerializer.Deserialize<Weather>(File.ReadAllText(WeatherPath)) : null;
            return saved?.City == Env("CITY") ? saved : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException) { return null; }
    }

    private static (string Text, bool Rain) Describe(Weather w)
    {
        var age = DateTime.UtcNow - w.At;
        var note = age > TimeSpan.FromHours(1) ? $"  ·  as of {w.At.ToLocalTime():HH:mm}" : "";
        return (w.Text + note, w.Rain && age < TimeSpan.FromHours(3));
    }

    public static (string Text, bool Rain)? CachedWeather() => SavedWeather() is { } w ? Describe(w) : null;

    public static async Task<(string Text, bool Rain)> WeatherAsync(TimeSpan? maxAge = null)
    {
        var saved = SavedWeather();
        try
        {
            if (saved != null && DateTime.UtcNow - saved.At < (maxAge ?? TimeSpan.FromMinutes(10))) return Describe(saved);
            var city = Env("CITY");
            double lat = saved?.Lat ?? 0, lon = saved?.Lon ?? 0;
            if (saved == null) // koordinat kota cukup dicari sekali
            {
                using var geo = JsonDocument.Parse(await Http.GetStringAsync("https://geocoding-api.open-meteo.com/v1/search?count=1&name=" + Uri.EscapeDataString(city)));
                var p = geo.RootElement.GetProperty("results")[0];
                lat = p.GetProperty("latitude").GetDouble(); lon = p.GetProperty("longitude").GetDouble();
            }
            var url = FormattableString.Invariant($"https://api.open-meteo.com/v1/forecast?latitude={lat}&longitude={lon}&current=temperature_2m&hourly=precipitation_probability&forecast_hours=12&timezone=auto");
            using var w = JsonDocument.Parse(await Http.GetStringAsync(url));
            var temp = w.RootElement.GetProperty("current").GetProperty("temperature_2m").GetDouble();
            var chance = w.RootElement.GetProperty("hourly").GetProperty("precipitation_probability").EnumerateArray()
                .Select(v => v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0).DefaultIfEmpty(0).Max();
            var fresh = new Weather(DateTime.UtcNow, city, lat, lon, $"{city}  {temp:0}°C  ·  rain chance {chance:0}%", chance >= 60);
            Directory.CreateDirectory(ConfigurationService.DataDirectory);
            File.WriteAllText(WeatherPath, JsonSerializer.Serialize(fresh));
            return Describe(fresh);
        }
        catch (Exception ex)
        {
            Logger.Warn("Weather failed: " + ex.GetType().Name);
            return saved != null ? Describe(saved) : ("Weather unavailable", false);
        }
    }

    public static async Task<string?> TranscribeAsync(byte[] wav)
    {
        var key = Env("GROQ_API_KEY");
        if (key == "") return null;
        try
        {
            using var form = new MultipartFormDataContent { { new ByteArrayContent(wav), "file", "voice.wav" }, { new StringContent("whisper-large-v3-turbo"), "model" } };
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.groq.com/openai/v1/audio/transcriptions") { Content = form };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var res = await Groq.SendAsync(req);
            if (!res.IsSuccessStatusCode) return null;
            using var json = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            return json.RootElement.GetProperty("text").GetString();
        }
        catch (Exception ex) { Logger.Warn("Transcribe failed: " + ex.GetType().Name); return null; }
    }
}
