using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace BattleMode.Services;

/// <summary>Satu pertemuan kelas. Waktu dalam UTC.</summary>
public record ClassSession(string Id, DateTime StartUtc, DateTime EndUtc, string Course, string Component,
    string ClassCode, int Number, string Mode, string JoinUrl)
{
    public string Title => $"[{Component}] {Course}";
    public string Description => $"Class {ClassCode}, session {Number}" + (Mode == "" ? "" : $" ({Mode})") + (JoinUrl == "" ? "" : "\n" + JoinUrl);
}

/// <summary>Hasil ambil jadwal. Complete = false kalau ada permintaan yang gagal (jangan hapus acara lama).</summary>
public sealed record FetchResult(List<ClassSession> Sessions, bool Complete, int Periods, int Classes,
    int Listed, int Past, int NoTime, int Estimated, int Failed)
{
    public string Stats => $"periode={Periods} kelas={Classes} sesi={Listed} lewat={Past} tanpaWaktu={NoTime} " +
        $"jamPerkiraan={Estimated} gagal={Failed} hasil={Sessions.Count}";
}

public sealed class BinusLoginRequiredException : Exception
{
    public BinusLoginRequiredException() : base("Sesi BINUSMAYA habis. Klik kanan ikon tray, pilih Login BINUSMAYA.") { }
}

/// <summary>
/// Klien API LMS BINUSMAYA (tidak resmi, bisa berubah kapan saja). Hanya memakai GET.
/// Header didapat dari login di BinusLoginWindow.
/// </summary>
public sealed class BinusMayaClient
{
    private const string Base = "https://apim-bm7-prod-web.azure-api.net/func-bm7-course-prod";
    private readonly HttpClient _http;
    private readonly IReadOnlyDictionary<string, string> _headers;

    public BinusMayaClient(HttpClient http, IReadOnlyDictionary<string, string> headers)
    {
        _http = http;
        _headers = headers;
    }

    /// <summary>GET dengan 3 kali percobaan untuk gangguan sementara. 404 = tidak ada data.</summary>
    private async Task<JsonElement> GetAsync(string path)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, Base + path);
                foreach (var (name, value) in _headers) req.Headers.TryAddWithoutValidation(name, value);
                req.Headers.TryAddWithoutValidation("accept", "application/json");
                using var res = await _http.SendAsync(req);
                if (res.StatusCode == HttpStatusCode.Unauthorized) throw new BinusLoginRequiredException();
                if (res.StatusCode == HttpStatusCode.NotFound) return Parse("null");
                if (!res.IsSuccessStatusCode)
                    throw new HttpRequestException($"BINUSMAYA menjawab {(int)res.StatusCode}.", null, res.StatusCode);
                var text = await res.Content.ReadAsStringAsync();
                return Parse(string.IsNullOrWhiteSpace(text) ? "null" : text);
            }
            catch (Exception ex) when (attempt < 3 && IsTemporary(ex))
            {
                await Task.Delay(RetryDelay * attempt);
            }
        }
    }

    /// <summary>Jeda antar percobaan ulang.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(1);

    private static bool IsTemporary(Exception ex) =>
        ex is TaskCanceledException ||
        ex is HttpRequestException h && (h.StatusCode == null || h.StatusCode == HttpStatusCode.TooManyRequests || (int)h.StatusCode >= 500);

    private static JsonElement Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static IEnumerable<JsonElement> Array(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("data", out var data)) e = data;
        return e.ValueKind == JsonValueKind.Array ? e.EnumerateArray() : Enumerable.Empty<JsonElement>();
    }

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v.ToString() : "";

    private static bool Flag(JsonElement e, string name) => string.Equals(Str(e, name), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>Hanya nama kolom, untuk log diagnosis (tanpa isi).</summary>
    private static string Keys(JsonElement e) =>
        e.ValueKind == JsonValueKind.Object ? string.Join(",", e.EnumerateObject().Select(p => p.Name)) : e.ValueKind.ToString();

    private static DateTime? Time(JsonElement e, params string[] names)
    {
        foreach (var name in names)
            if (ParseUtc(Str(e, name)) is { } t) return t;
        return null;
    }

    /// <summary>Waktu tanpa zona dari LMS dianggap WIB (UTC+7).</summary>
    public static DateTime? ParseUtc(string text)
    {
        if (!DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t)) return null;
        if (t.Year < 2000) return null; // "0001-01-01" = belum diisi
        return t.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(t.AddHours(-7), DateTimeKind.Utc) : t.ToUniversalTime();
    }

    private sealed record Pending(JsonElement Session, string Course, string Component, string ClassCode);

    /// <summary>Semua pertemuan periode berjalan/mendatang yang belum selesai lebih dari sehari lalu.</summary>
    public async Task<FetchResult> GetSessionsAsync(DateTime nowUtc, Action<string>? log = null)
    {
        log ??= _ => { };
        var root = await GetAsync("/AcademicPeriod/RunningAndUpcoming");
        var periods = Array(root).ToList();
        // Semester lama dilewati supaya hemat kuota: hanya yang berjalan dan yang sesudah periode aktif.
        var activeCode = periods.Where(p => Flag(p, "isActiveRunningPeriod")).Select(p => Str(p, "academicPeriod")).FirstOrDefault() ?? "";
        var codes = periods
            .Where(p => activeCode == "" || Flag(p, "isRunningPeriod") || string.CompareOrdinal(Str(p, "academicPeriod"), activeCode) >= 0)
            .OrderByDescending(p => Flag(p, "isActiveRunningPeriod")).ThenByDescending(p => Flag(p, "isRunningPeriod"))
            .Select(p => Str(p, "academicPeriod")).Where(c => c != "").Distinct().ToList();
        log($"BINUS periode: {(codes.Count == 0 ? "tidak ada; jawaban=" + Keys(root) : string.Join(",", codes))}");
        if (codes.Count == 0) throw new InvalidOperationException("Tidak ada periode akademik di BINUSMAYA.");

        int failed = 0, past = 0, noTime = 0, estimated = 0, listed = 0;
        var classes = new Dictionary<string, (JsonElement Class, string Component)>();
        foreach (var code in codes)
        {
            var period = Uri.EscapeDataString(code);
            try
            {
                foreach (var component in Array(await GetAsync($"/Course/Period/{period}/ClassComponentList/Student")))
                {
                    var comp = component.ToString();
                    foreach (var cls in Array(await GetAsync($"/Course/Period/{period}/Component/{Uri.EscapeDataString(comp)}/Student")))
                    {
                        var classId = Str(cls, "classId");
                        if (classId == "") { log("BINUS kelas tanpa classId, kolom: " + Keys(cls)); failed++; continue; }
                        classes[classId + "|" + comp] = (cls, comp);
                    }
                }
            }
            catch (Exception ex) when (ex is not BinusLoginRequiredException)
            {
                log($"BINUS periode {code} gagal: {ex.GetType().Name} {ex.Message}");
                failed++;
            }
        }
        log($"BINUS kelas: {classes.Count}");

        var pending = new Dictionary<string, Pending>();
        bool shown = false;
        foreach (var (cls, comp) in classes.Values)
        {
            try
            {
                var detail = await GetAsync($"/ClassSession/Class/{Uri.EscapeDataString(Str(cls, "classId"))}/Student");
                if (detail.ValueKind != JsonValueKind.Object || !detail.TryGetProperty("sessions", out var sessions))
                {
                    log("BINUS kelas tanpa daftar sesi, kolom: " + Keys(detail));
                    continue;
                }
                var course = Str(detail, "courseTitleEn") is { Length: > 0 } t ? t : Str(cls, "courseName");
                var classCode = Str(detail, "classCode") is { Length: > 0 } c ? c : Str(cls, "classCode");
                foreach (var s in Array(sessions))
                {
                    listed++;
                    if (!shown) { shown = true; log($"BINUS kolom sesi: {Keys(s)} | dateEnd={Str(s, "dateEnd")}"); }
                    if (Time(s, "dateEnd", "endDate") < nowUtc.AddDays(-1)) { past++; continue; }
                    var id = Str(s, "id");
                    if (id == "") { noTime++; continue; }
                    pending[id] = new Pending(s, course, comp, classCode);
                }
            }
            catch (Exception ex) when (ex is not BinusLoginRequiredException)
            {
                log($"BINUS kelas gagal: {ex.GetType().Name} {ex.Message}");
                failed++;
            }
        }
        log($"BINUS sesi: {listed}, lewat: {past}, diambil detailnya: {pending.Count}");

        // Detail diambil 4 sekaligus: satu per satu bisa makan waktu bermenit-menit.
        using var slots = new SemaphoreSlim(4);
        var details = await Task.WhenAll(pending.Select(async pair =>
        {
            await slots.WaitAsync();
            try
            {
                var d = await GetAsync($"/ClassSession/Session/{Uri.EscapeDataString(pair.Key)}/Resource/Student?isWeb=true");
                return (pair.Key, Info: pair.Value, Detail: d, Error: (string?)null);
            }
            catch (Exception ex) when (ex is not BinusLoginRequiredException)
            {
                return (pair.Key, Info: pair.Value, Detail: default(JsonElement), Error: (string?)(ex.GetType().Name + " " + ex.Message));
            }
            finally { slots.Release(); }
        }));

        var result = new List<ClassSession>();
        bool shownDetail = false, shownError = false;
        foreach (var (id, info, d, error) in details)
        {
            if (error != null)
            {
                failed++;
                if (!shownError) { shownError = true; log("BINUS detail sesi gagal: " + error); }
            }
            else if (!shownDetail) { shownDetail = true; log($"BINUS kolom detail: {Keys(d)} | dateStart={Str(d, "dateStart")}"); }

            var s = info.Session;
            var start = Time(d, "dateStart", "startDate") ?? Time(s, "dateStart", "startDate");
            var end = Time(d, "dateEnd", "endDate") ?? Time(s, "dateEnd", "endDate");
            bool guessed = false;
            if (start == null && end != null) { start = end.Value.AddMinutes(-100); guessed = true; }
            if (start != null && (end == null || end <= start)) { end = start.Value.AddMinutes(100); guessed = true; }
            if (start == null || end == null) { noTime++; continue; }
            if (end < nowUtc.AddDays(-1)) { past++; continue; }
            if (guessed) estimated++;
            int.TryParse(Str(s, "classSessionNumber"), out var number);
            result.Add(new ClassSession(id, start.Value, end.Value,
                info.Course + (guessed ? " (estimated time)" : ""), info.Component, info.ClassCode, number,
                Str(d, "deliveryMode"), Str(d, "joinUrl")));
        }
        return new FetchResult(result.OrderBy(x => x.StartUtc).ToList(), failed == 0, codes.Count, classes.Count,
            listed, past, noTime, estimated, failed);
    }

    public static string ToIcs(IEnumerable<ClassSession> sessions)
    {
        static string Esc(string s) => s.Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace("\r", "").Replace("\n", "\\n");
        static string Utc(DateTime t) => t.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var sb = new StringBuilder();
        void Line(string s)
        {
            // Baris .ics maksimal 75 byte; sambungannya diawali spasi.
            int bytes = 0;
            foreach (var rune in s.EnumerateRunes())
            {
                if (bytes + rune.Utf8SequenceLength > 74) { sb.Append("\r\n "); bytes = 1; }
                sb.Append(rune.ToString());
                bytes += rune.Utf8SequenceLength;
            }
            sb.Append("\r\n");
        }
        Line("BEGIN:VCALENDAR");
        Line("VERSION:2.0");
        Line("PRODID:-//BattleMode//BINUSMAYA//ID");
        foreach (var s in sessions)
        {
            Line("BEGIN:VEVENT");
            Line($"UID:{s.Id}@binusmaya.battlemode");
            Line("DTSTAMP:" + Utc(DateTime.UtcNow));
            Line("DTSTART:" + Utc(s.StartUtc));
            Line("DTEND:" + Utc(s.EndUtc));
            Line("SUMMARY:" + Esc(s.Title));
            Line("DESCRIPTION:" + Esc(s.Description));
            Line("END:VEVENT");
        }
        Line("END:VCALENDAR");
        return sb.ToString();
    }
}
