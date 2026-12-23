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
    private readonly Window _side, _chat;
    private readonly System.Windows.Shapes.Path _seconds = new() { Stroke = Brush("#5EE6D0"), StrokeThickness = 3,
        StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    private readonly TextBlock _weather = Text("Loading weather…", 14);
    private readonly StackPanel _agenda = new();
    private readonly TextBlock _answer = Text("", 14);
    private readonly TextBox _ask = new() { FontSize = 14, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Brush("#E8F6F5"), CaretBrush = Brush("#5EE6D0") };
    private readonly AvaEyes _eyes = new(64);
    private List<Item> _items = new();
    private readonly TextBlock _clock = new() { FontSize = 40, FontWeight = FontWeights.Light, Foreground = Brush("#E8F6F5") },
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
        Setup(this, 360);
        Left = area.Left + 24; Top = area.Top + 24;

        // Widget 1, kiri atas: agenda.
        var agenda = new ScrollViewer { Content = _agenda, Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Content = Card(Heading("Agenda"), _next, agenda);

        // Widget 2, kanan atas: jam di dalam cincin detik, tanggal, cuaca.
        _clock.HorizontalAlignment = HorizontalAlignment.Center; _clock.VerticalAlignment = VerticalAlignment.Center;
        var dial = Hud.Orbit(176, _clock);
        dial.Children.Add(_seconds);
        _power.TextAlignment = _weather.TextAlignment = TextAlignment.Center;
        _side = Satellite(240, Card(dial, _power, Line(), _weather));
        _side.Left = area.Right - 264; _side.Top = area.Top + 24;

        // Widget 3, kiri bawah: Ava.
        _eyes.Height = 30; _eyes.HorizontalAlignment = HorizontalAlignment.Center; _eyes.VerticalAlignment = VerticalAlignment.Center;
        var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        title.Children.Add(Heading("Ask Ava"));
        title.Children.Add(Text("Type and press Enter, or hold Ctrl+Alt+J", 12, "#8FA9AD"));
        var head = Columns(GridLength.Auto, Hud.Orbit(72, _eyes), title);
        var close = Pill("✕", Dismiss); close.HorizontalAlignment = HorizontalAlignment.Right; close.VerticalAlignment = VerticalAlignment.Top;
        close.Margin = new Thickness(0); Grid.SetColumn(close, 1); head.Children.Add(close);
        var input = new Border { Child = _ask, Background = Brush("#10202A"), BorderBrush = Brush("#335EE6D0"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16), Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 10, 0, 8) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(Pill("Daily report", () => { var r = Briefing(_items, _problem != null, _rain); _answer.Text = r; Say(r); }));
        actions.Children.Add(Pill("Update calendar", () => _ = UpdateAsync()));
        var reply = new ScrollViewer { Content = _answer, MaxHeight = 180, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _chat = Satellite(360, Card(head, input, actions, reply));
        _chat.Left = area.Left + 24;
        // Agenda tidak boleh menabrak widget Ava di bawahnya.
        _chat.SizeChanged += (_, _) => agenda.MaxHeight = Math.Max(90, area.Height - _chat.ActualHeight - 190);

        _tick.Tick += (_, _) => Tick();
        WidgetDrag.Attach(this, "agenda");
        WidgetDrag.Attach(_side, "jam");
        WidgetDrag.Attach(_chat, "ai", keepBottom: true);
        _ask.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter || string.IsNullOrWhiteSpace(_ask.Text)) return;
            var q = _ask.Text; _ask.Clear();
            await SendAsync(q);
        };
        // Alt+F4 hanya menyembunyikan, supaya widget tetap siap.
        foreach (var w in new[] { this, _side, _chat })
            w.Closing += (_, e) => { if (!_closed) { e.Cancel = true; Dismiss(); } };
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

    private void SetOpacity(double value) { Opacity = value; _side.Opacity = value; _chat.Opacity = value; }
    private void ShowAll() { Show(); _side.Show(); _chat.Show(); }
    private void HideAll() { Hide(); _side.Hide(); _chat.Hide(); }

    private int _motion; // membatalkan penyembunyian kalau widget dibuka lagi selagi animasi keluar

    /// <summary>Tiap widget muncul / pergi dari sisinya sendiri, berurutan.</summary>
    private (Window Window, Point Origin)[] Widgets => new[]
        { ((Window)this, new Point(0, 0)), (_side, new Point(1, 0)), (_chat, new Point(0, 1)) };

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
        _eyes.Emotion = Mood.Serious;
        State(text, Mood.Serious);
        Say(text);
    }

    public async void Open(bool speak)
    {
        _wanted = true;
        _motion++;
        _pill?.Close(); _pill = null; // jawabannya sudah ada di widget
        Tick(); _tick.Start();
        // Disembunyikan dulu sebelum Show, supaya tidak berkedip penuh satu frame.
        foreach (var (w, _) in Widgets)
        {
            var content = (FrameworkElement)w.Content;
            content.BeginAnimation(OpacityProperty, null);
            content.Opacity = 0;
        }
        SetOpacity(1); ShowAll();
        var delay = 0;
        foreach (var (w, origin) in Widgets) { Hud.Reveal((FrameworkElement)w.Content, origin, delay); delay += 110; }
        var turn = _turn;
        await _local;
        _eyes.Emotion = _rain ? Mood.Serious : Mood.Happy;
        _eyes.Set(_eyes.Emotion);
        if (speak && !_closed && turn == _turn) Say(Briefing(_items, _problem != null, _rain));
        _ = RefreshAsync(TimeSpan.FromMinutes(15));
    }

    /// <summary>Sembunyikan saja: suara AI tetap terdengar.</summary>
    public async void Dismiss()
    {
        if (!_wanted) return;
        _wanted = false;
        _tick.Stop();
        var id = ++_motion;
        foreach (var (w, origin) in Widgets) Hud.Conceal((FrameworkElement)w.Content, origin);
        await Task.Delay(Hud.Ms(280));
        if (id == _motion && !_closed) HideAll();
    }

    public void StopVoice()
    {
        _turn++; // jawaban yang masih diproses dibuang
        StopSpeech();
        Duck(false);
        _eyes.Set(Mood.Idle);
        _pill?.Close(); _pill = null;
    }

    public void Destroy()
    {
        if (_closed) return;
        _closed = true; _wanted = false;
        _tick.Stop(); _data.Stop();
        StopVoice();
        _side.Close(); _chat.Close(); Close();
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    private bool _listening;

    private VoicePill? _pill; // hanya untuk Ctrl+Alt+J selagi widget tertutup

    /// <summary>Perbarui teks dan mata di widget, dan di kapsul kalau sedang dipakai.</summary>
    private void State(string? text, Mood mood)
    {
        if (text != null) _answer.Text = text;
        _eyes.Set(mood);
        _pill?.Update(text, mood, _eyes.Emotion);
    }

    private int _turn; // jawaban lama diabaikan kalau user sudah bertanya lagi

    private static void Duck(bool on) => (Application.Current as App)?.Audio.SetDucked(on);

    private async Task SendAsync(string q)
    {
        var turn = ++_turn;
        StopSpeech();
        _eyes.Emotion = Mood.Idle;
        State(q + "\nThinking…", Mood.Thinking);
        var clock = Stopwatch.StartNew();
        var raw = await Jarvis.AskAsync(q);
        Logger.Info($"Voice timing: AI {clock.ElapsedMilliseconds} ms");
        if (_closed || turn != _turn) return;
        var (mood, a) = AvaEyes.Parse(raw);
        _eyes.Emotion = mood;
        State(q + "\n\n" + a, Mood.Thinking);
        Say(a);
        ShowAgendaLocal(); // tugas baru dari AI langsung muncul
    }

    private async void ShowAgendaLocal()
    {
        var (items, problem) = await Hub.AgendaAsync(TimeSpan.MaxValue);
        ShowAgenda(items, problem);
    }

    /// <summary>Hold J to talk (max 20 s). Widgets stay closed; if they are already open, a tap focuses the text box.</summary>
    public async Task TalkAsync()
    {
        if (_listening) return;
        _listening = true;
        try
        {
            var turn = ++_turn; // memotong jawaban sebelumnya
            _pill = _wanted ? null : VoicePill.Open();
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
                State("Listening… (release J to send)", Mood.Listening);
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
                if (held < 300)
                {
                    _listening = false; Duck(false);
                    if (_pill == null) { State("", Mood.Idle); FocusAsk(); }
                    else { State("Hold Ctrl+Alt+J while you talk.", Mood.Idle); _pill.CloseAfter(2500); }
                    return;
                }
            }
            _listening = false; // boleh memotong selagi AI berpikir atau bicara
            if (_closed) return;
            State("Transcribing…", Mood.Thinking);
            var q = await Hub.TranscribeAsync(audio.ToArray());
            Logger.Info($"Voice timing: transcribe {clock.ElapsedMilliseconds} ms");
            if (_closed || turn != _turn) return;
            if (string.IsNullOrWhiteSpace(q))
            {
                Duck(false);
                State("I could not hear that. Check the API key, microphone and internet.", Mood.Offline);
                _pill?.CloseAfter(7000);
            }
            else await SendAsync(q);
        }
        catch (Exception ex)
        {
            Logger.Warn("Mic failed: " + ex.GetType().Name);
            _listening = false;
            Duck(false);
            if (!_closed) State("The microphone cannot be used.", Mood.Offline);
            _pill?.CloseAfter(7000);
        }
    }

    public void FocusAsk() { _chat.Activate(); _ask.Focus(); }

    private static void Setup(Window w, double width)
    {
        w.Width = width; w.SizeToContent = SizeToContent.Height; w.WindowStyle = WindowStyle.None;
        w.AllowsTransparency = true; w.Background = Brushes.Transparent; w.Topmost = true; w.ShowInTaskbar = false;
        w.ShowActivated = false; w.FontFamily = new FontFamily("Bahnschrift, Segoe UI");
    }

    private static Window Satellite(double width, UIElement content)
    {
        var w = new Window { Content = content };
        Setup(w, width);
        return w;
    }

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
        _seconds.Data = Hud.Arc(88, 86, now.Second / 60.0);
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
        State(null, Mood.Speaking);
        var result = await AvaVoice.SpeakAsync(text);
        if (id != _speech || _closed) return;
        if (result == VoiceResult.Done) { Duck(false); State(null, _eyes.Emotion); _pill?.CloseAfter(3000); }
        if (result != VoiceResult.Failed) return;
        Duck(false);
        State(null, Mood.Offline); // belum ada rekaman: cukup teks, tidak ganti suara
        _pill?.CloseAfter(9000);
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
            Background = Brush("#10202A"), CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 4, 0, 4) };
    }

    private static Border Card(params UIElement[] children)
    {
        var panel = new StackPanel();
        foreach (var c in children) panel.Children.Add(c);
        return Hud.Panel(panel);
    }

    private static SolidColorBrush Brush(string hex) => new((Color)ColorConverter.ConvertFromString(hex));
    private static TextBlock Text(string t, double size, string color = "#E8F6F5") =>
        new() { Text = t, FontSize = size, Foreground = Brush(color), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
}
