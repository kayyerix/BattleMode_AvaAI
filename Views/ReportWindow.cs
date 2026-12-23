using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using NAudio.Utils;
using NAudio.Wave;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using BattleMode.Services;

namespace BattleMode.Views;

public sealed class ReportWindow : Window
{
    private readonly StackPanel _root = new();
    private readonly TextBlock _weather = Text("Loading weather…", 14);
    private readonly StackPanel _agenda = new();
    private readonly TextBlock _answer = Text("", 14);
    private readonly TextBox _ask = new() { FontSize = 14, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Brush("#E8F6F5"), CaretBrush = Brush("#5EE6D0") };
    private readonly AvaEyes _eyes = new(64);
    private List<Item> _items = new();
    private readonly TextBlock _clock = new() { FontSize = 44, FontWeight = FontWeights.Light, Foreground = Brush("#E8F6F5") },
        _power = Text("", 12, "#8FA9AD"), _next = Text("", 14, "#8FF2E2");
    private readonly System.Windows.Threading.DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _closed, _wanted;
    private readonly System.Windows.Threading.DispatcherTimer _data = new() { Interval = TimeSpan.FromMinutes(5) };
    private readonly Task _local;
    private bool _rain;
    private string? _problem, _drawn;

    /// <summary>Area layar saat widget dibuat; kalau berubah, widget dibuat ulang.</summary>
    public Rect Area { get; } = SystemParameters.WorkArea;

    public ReportWindow()
    {
        var area = SystemParameters.WorkArea;
        Width = 340; SizeToContent = SizeToContent.Height; MaxHeight = area.Height - 32;
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        Topmost = true; ShowInTaskbar = false; ShowActivated = false;
        Left = area.Right - Width - 16; Top = area.Top + 16;

        // Satu panel, dibaca dari atas: waktu, agenda, Ava.
        _clock.FontSize = 36;
        var time = new StackPanel(); time.Children.Add(_clock); time.Children.Add(_power);
        _weather.TextAlignment = TextAlignment.Right; _weather.FontSize = 12; _weather.VerticalAlignment = VerticalAlignment.Center;
        var top = Columns(GridLength.Auto, time, _weather);
        var agenda = new ScrollViewer { Content = _agenda, MaxHeight = 210, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        _eyes.Height = 36; _eyes.Margin = new Thickness(0, 0, 10, 0);
        var title = Heading("Ava"); title.VerticalAlignment = VerticalAlignment.Center;
        var ava = Columns(GridLength.Auto, _eyes, title);
        var close = Pill("✕", Dismiss); close.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(close, 1); ava.Children.Add(close);
        var reply = new ScrollViewer { Content = _answer, MaxHeight = 180, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var input = new Border { Child = _ask, Background = Brush("#10202A"), BorderBrush = Brush("#1AFFFFFF"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 6, 0, 8),
            ToolTip = "Type and press Enter, or hold Ctrl+Alt+J" };
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(Pill("Daily report", () => { var r = Briefing(_items, _problem != null, _rain); _answer.Text = r; Say(r); }));
        actions.Children.Add(Pill("Update calendar", () => _ = UpdateAsync()));

        Card(_root, 0, top, Line(), _next, agenda, Line(), ava, reply, input, actions);
        _tick.Tick += (_, _) => Tick();
        Content = new ScrollViewer { Content = _root, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
        WidgetDrag.Attach(this, "panel");
        _ask.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter || string.IsNullOrWhiteSpace(_ask.Text)) return;
            var q = _ask.Text; _ask.Clear();
            await SendAsync(q);
        };
        // Alt+F4 hanya menyembunyikan, supaya widget tetap siap.
        Closing += (_, e) => { if (!_closed) { e.Cancel = true; Dismiss(); } };
        var pulse = new DoubleAnimation(1, .65, TimeSpan.FromSeconds(1.2)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(pulse, 20);
        _next.BeginAnimation(OpacityProperty, pulse);
        // Data disegarkan di latar belakang, juga saat widget tersembunyi.
        _data.Tick += async (_, _) => await RefreshAsync(TimeSpan.FromMinutes(60));
        _data.Start();
        _local = LoadAsync();
    }

    /// <summary>Isi dari salinan di laptop dulu (instan, tanpa internet), lalu segarkan di belakang.</summary>
    private async Task LoadAsync()
    {
        if (Hub.CachedWeather() is { } w) ShowWeather(w.Text, w.Rain);
        var (items, problem) = await Hub.AgendaAsync(TimeSpan.MaxValue);
        ShowAgenda(items, problem);
        _ = RefreshAsync(TimeSpan.FromMinutes(60));
    }

    public async Task RefreshAsync(TimeSpan agendaAge)
    {
        async Task Agenda() { var (items, problem) = await Hub.AgendaAsync(agendaAge); ShowAgenda(items, problem); }
        async Task Weather() { var (text, rain) = await Hub.WeatherAsync(TimeSpan.FromMinutes(30)); ShowWeather(text, rain); }
        try { await Task.WhenAll(Agenda(), Weather()); } // masing-masing tampil begitu selesai
        catch (Exception ex) { Logger.Warn("Widget refresh failed: " + ex.GetType().Name); }
    }

    private void ShowWeather(string text, bool rain)
    {
        _rain = rain;
        _weather.Text = text.Replace("  ·  ", "\n").Replace("  ", "\n");
    }

    private void ShowAgenda(List<Item> items, string? problem)
    {
        if (_closed) return;
        _items = items; _problem = problem; Tick();
        var drawn = $"{DateTime.Today:d}|{problem}|{string.Join("|", items.Take(6))}";
        if (drawn == _drawn) return;
        _drawn = drawn;
        _agenda.Children.Clear();
        var day = DateTime.MinValue;
        foreach (var i in items.Take(6))
        {
            var date = i.Start.Date < DateTime.Today ? DateTime.Today : i.Start.Date;
            if (date != day)
            {
                day = date;
                _agenda.Children.Add(Text(date == DateTime.Today ? "Today" : date == DateTime.Today.AddDays(1) ? "Tomorrow"
                    : date.ToString("dddd, d MMM", System.Globalization.CultureInfo.InvariantCulture), 12, "#8FA9AD"));
            }
            _agenda.Children.Add(Row(i));
        }
        if (items.Count == 0 && problem == null) _agenda.Children.Add(Text("No events in the next 7 days", 14));
        if (problem != null) _agenda.Children.Add(Text(problem, 12, "#8FA9AD"));
    }

    private void SetOpacity(double value) { Opacity = value; }
    private void ShowAll() { Show(); }
    private void HideAll() { Hide(); }

    /// <summary>Render sekali secara tak terlihat supaya tampilan pertama tidak tersendat.</summary>
    public async void Prewarm()
    {
        SetOpacity(0); ShowAll();
        await Task.Delay(300);
        if (_closed) return;
        if (!_wanted) HideAll();
        SetOpacity(1);
    }

    public bool Shown => _wanted;

    /// <summary>Ava bicara sendiri (pengingat), tanpa menampilkan widget dan tanpa memotong mic.</summary>
    public void Announce(string text)
    {
        if (_listening) return;
        _answer.Text = text;
        _eyes.Emotion = Mood.Serious;
        Say(text);
    }

    public async void Open(bool speak)
    {
        _wanted = true;
        Tick(); _tick.Start();
        SetOpacity(1); ShowAll();
        var turn = _turn;
        await _local;
        _eyes.Emotion = _rain ? Mood.Serious : Mood.Happy;
        _eyes.Set(_eyes.Emotion);
        if (speak && !_closed && turn == _turn) Say(Briefing(_items, _problem != null, _rain));
        _ = RefreshAsync(TimeSpan.FromMinutes(15));
    }

    /// <summary>Sembunyikan saja: suara AI tetap terdengar.</summary>
    public void Dismiss()
    {
        _wanted = false;
        _tick.Stop();
        HideAll();
    }

    public void StopVoice()
    {
        _turn++; // jawaban yang masih diproses dibuang
        StopSpeech();
        Duck(false);
        _eyes.Set(Mood.Idle);
    }

    public void Destroy()
    {
        if (_closed) return;
        _closed = true; _wanted = false;
        _tick.Stop(); _data.Stop();
        StopVoice();
        Close();
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    private bool _listening;

    private int _turn; // jawaban lama diabaikan kalau user sudah bertanya lagi

    private static void Duck(bool on) => (Application.Current as App)?.Audio.SetDucked(on);

    private async Task SendAsync(string q)
    {
        var turn = ++_turn;
        StopSpeech();
        _eyes.Emotion = Mood.Idle;
        _answer.Text = q + "\nThinking…";
        _eyes.Set(Mood.Thinking);
        var clock = Stopwatch.StartNew();
        var raw = await Jarvis.AskAsync(q);
        Logger.Info($"Voice timing: AI {clock.ElapsedMilliseconds} ms");
        if (_closed || turn != _turn) return;
        var (mood, a) = AvaEyes.Parse(raw);
        _eyes.Emotion = mood;
        _answer.Text = q + "\n\n" + a;
        Say(a);
        ShowAgendaLocal(); // tugas baru dari AI langsung muncul
    }

    private async void ShowAgendaLocal()
    {
        var (items, problem) = await Hub.AgendaAsync(TimeSpan.MaxValue);
        ShowAgenda(items, problem);
    }

    /// <summary>Hold J to talk (max 20 s); a short tap opens the text box.</summary>
    public async Task TalkAsync()
    {
        if (_listening) return;
        _listening = true;
        try
        {
            var turn = ++_turn; // memotong jawaban sebelumnya
            StopSpeech();
            _ = Hub.WarmUpGroqAsync();
            var audio = new MemoryStream();
            var clock = Stopwatch.StartNew();
            using (var mic = new WaveInEvent { WaveFormat = new WaveFormat(16000, 16, 1), BufferMilliseconds = 50 })
            using (var writer = new WaveFileWriter(new IgnoreDisposeStream(audio), mic.WaveFormat))
            {
                var stopped = new TaskCompletionSource();
                mic.DataAvailable += (_, e) => writer.Write(e.Buffer, 0, e.BytesRecorded);
                mic.RecordingStopped += (_, _) => stopped.TrySetResult();
                mic.StartRecording();
                _answer.Text = "Listening… (release J to send)";
                _eyes.Set(Mood.Listening);
                while (!_closed && (GetAsyncKeyState('J') & 0x8000) != 0 && clock.Elapsed.TotalSeconds < 20)
                {
                    // Musik diturunkan hanya kalau tombol benar-benar ditahan.
                    if (clock.ElapsedMilliseconds > 200) Duck(true);
                    await Task.Delay(30);
                }
                var held = clock.ElapsedMilliseconds;
                if (held >= 300) await Task.Delay(150); // suku kata terakhir tidak terpotong
                mic.StopRecording();
                await stopped.Task;
                clock.Restart();
                if (held < 300) { _listening = false; Duck(false); _eyes.Set(Mood.Idle); _answer.Text = ""; FocusAsk(); return; }
            }
            _listening = false; // boleh memotong selagi AI berpikir atau bicara
            if (_closed) return;
            _answer.Text = "Transcribing…";
            _eyes.Set(Mood.Thinking);
            var q = await Hub.TranscribeAsync(audio.ToArray());
            Logger.Info($"Voice timing: transcribe {clock.ElapsedMilliseconds} ms");
            if (_closed || turn != _turn) return;
            if (string.IsNullOrWhiteSpace(q))
            {
                Duck(false);
                _eyes.Set(Mood.Offline);
                _answer.Text = "I could not hear that. Check the API key, microphone and internet.";
            }
            else await SendAsync(q);
        }
        catch (Exception ex)
        {
            Logger.Warn("Mic failed: " + ex.GetType().Name);
            _listening = false;
            Duck(false);
            _eyes.Set(Mood.Offline);
            if (!_closed) _answer.Text = "The microphone cannot be used.";
        }
    }

    public void FocusAsk() { Activate(); _ask.Focus(); }

    private static Grid Columns(GridLength first, UIElement left, UIElement right)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = first });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(right, 1);
        g.Children.Add(left); g.Children.Add(right);
        return g;
    }

    private static UIElement Line() => new Border { Height = 1, Background = Brush("#1AFFFFFF"), Margin = new Thickness(0, 10, 0, 6) };

    private static Border Pill(string label, Action action)
    {
        var pill = new Border { Tag = "pill", Child = Text(label, 12, "#8FF2E2"), Cursor = Cursors.Hand, Background = Brush("#185EE6D0"),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 1, 12, 1), Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center };
        pill.MouseLeftButtonDown += (_, e) => { e.Handled = true; action(); };
        return pill;
    }

    private async Task UpdateAsync()
    {
        var turn = ++_turn;
        StopSpeech();
        _answer.Text = "Updating your calendars…";
        _eyes.Set(Mood.Thinking);
        try
        {
            var (status, items, problem) = await Jarvis.UpdateCalendarsAsync();
            if (_closed || turn != _turn) return;
            ShowAgenda(items, problem);
            var report = status + " " + Briefing(items, problem != null, _rain);
            _answer.Text = report;
            Say(report);
        }
        catch (Exception ex)
        {
            Logger.Warn("Calendar update failed: " + ex.GetType().Name);
            _answer.Text = "The calendar update failed.";
            _eyes.Set(Mood.Sad);
        }
    }

    private void Tick()
    {
        var now = DateTime.Now;
        _clock.Text = now.ToString("HH:mm");
        var english = System.Globalization.CultureInfo.InvariantCulture;
        var level = System.Windows.Forms.SystemInformation.PowerStatus.BatteryLifePercent;
        var date = now.ToString("dddd, dd MMM", english);
        _power.Text = level <= 1 ? $"{date}\nBattery {level * 100:0}%" : date;
        var next = _items.FirstOrDefault(i => i.Start > now);
        var left = next == null ? TimeSpan.Zero : next.Start - now;
        _next.Text = next == null ? "" : $"{next.Title} starts in {(left.TotalDays >= 1 ? $"{(int)left.TotalDays} day(s)" : $"{(int)left.TotalHours} h {left.Minutes} min")}";
    }

    private static string Briefing(List<Item> items, bool problem, bool rain)
    {
        var english = System.Globalization.CultureInfo.InvariantCulture;
        var h = DateTime.Now.Hour;
        var s = $"Good {(h < 12 ? "morning" : h < 18 ? "afternoon" : "evening")}, Sir. It's {DateTime.Now.ToString("dddd, d MMMM", english)}. ";
        string Names(IEnumerable<Item> day) => string.Join("; ", day.OrderBy(i => i.Start).Take(8)
            .Select(i => i.Start.TimeOfDay == TimeSpan.Zero ? i.Title : $"{i.Title} at {i.Start.ToString("HH:mm", english)}"));
        var today = items.Where(i => i.Start.Date <= DateTime.Today).ToList();
        var tomorrow = items.Where(i => i.Start.Date == DateTime.Today.AddDays(1)).ToList();
        s += today.Count > 0 ? $"Today you have {today.Count}: {Names(today)}. " : "Your schedule is clear today. ";
        if (tomorrow.Count > 0) s += $"Tomorrow: {Names(tomorrow)}. ";
        var later = items.FirstOrDefault(i => i.Start.Date > DateTime.Today.AddDays(1));
        if (later != null) s += $"After that, {later.Title} on {later.Start.ToString("dddd", english)}. ";
        if (problem) s += "Note that some calendar data may be old. ";
        if (rain) s += "Rain is likely, so take an umbrella. ";
        return s + "Enjoy the music, Sir.";
    }

    private int _speech;

    private void StopSpeech()
    {
        _speech++;
        AvaVoice.Stop();
    }

    /// <summary>Ava (edge-tts, needs Python and internet); falls back to the Windows voice.</summary>
    private async void Say(string text)
    {
        StopSpeech();
        Duck(true); // tetap pelan selama suara disiapkan
        var id = _speech;
        _eyes.Set(Mood.Speaking);
        var result = await AvaVoice.SpeakAsync(text);
        if (id != _speech || _closed) return;
        if (result == VoiceResult.Done) { Duck(false); _eyes.Set(_eyes.Emotion); }
        if (result != VoiceResult.Failed) return;
        Duck(false);
        _eyes.Set(Mood.Offline); // belum ada rekaman: cukup teks, tidak ganti suara
    }

    private static TextBlock Heading(string t)
    {
        var h = Text(t, 20);
        h.FontWeight = FontWeights.SemiBold;
        return h;
    }

    private static UIElement Row(Item i)
    {
        var color = i.Source == "KAMPUS" ? "#5AA9FF" : "#4FE0A0";
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var time = Text(i.Start.TimeOfDay == TimeSpan.Zero ? "All day" : i.Start.ToString("HH:mm"), 12, color);
        var body = new StackPanel();
        body.Children.Add(Text(i.Title, 14));
        body.Children.Add(Text(i.Source == "KAMPUS" ? "Campus" : "Personal", 12, "#8FA9AD"));
        Grid.SetColumn(body, 1);
        grid.Children.Add(time);
        grid.Children.Add(body);
        return new Border { Child = grid, BorderBrush = Brush(color), BorderThickness = new Thickness(3, 0, 0, 0),
            Background = Brush("#10202A"), CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 4, 0, 4) };
    }

    private void Card(StackPanel target, double from, params UIElement[] children)
    {
        var panel = new StackPanel();
        foreach (var c in children) panel.Children.Add(c);
        target.Children.Add(Hud.Frame(panel, 0, reveal: false));
    }

    private static SolidColorBrush Brush(string hex) => new((Color)ColorConverter.ConvertFromString(hex));
    private static TextBlock Text(string t, double size, string color = "#E8F6F5") =>
        new() { Text = t, FontSize = size, Foreground = Brush(color), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
}
