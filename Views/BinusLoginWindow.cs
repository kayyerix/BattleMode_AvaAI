using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using BattleMode.Services;

namespace BattleMode.Views;

/// <summary>
/// Kamu login sendiri di halaman resmi Microsoft/BINUS. Aplikasi tidak menyimpan password,
/// hanya header API (token) yang dikirim LMS setelah login.
/// </summary>
public sealed class BinusLoginWindow : Window
{
    private static readonly string[] Keep = { "authorization", "roleid", "roid", "rolename", "academiccareer", "institution" };
    private readonly WebView2 _web = new();
    private readonly List<WebView2> _popups = new();
    private CoreWebView2Environment? _env;
    private bool _done;

    public bool Captured => _done;

    public BinusLoginWindow()
    {
        Title = "Login BINUSMAYA, lalu buka LMS > Schedule";
        Width = 1100; Height = 760; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Content = _web;
        // WebView2 harus dibuang di thread UI. Kalau dibiarkan ke garbage collector, aplikasi crash.
        Closed += (_, _) =>
        {
            foreach (var view in _popups) Release(view);
            _popups.Clear();
            Release(_web);
        };
        Loaded += async (_, _) =>
        {
            try
            {
                _env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(ConfigurationService.DataDirectory, "webview"));
                await Attach(_web);
                _web.CoreWebView2.Navigate("https://binusmaya.binus.ac.id/");
            }
            catch (Exception ex)
            {
                Logger.Error("BINUSMAYA login window failed.", ex);
                MessageBox.Show("Tidak bisa membuka jendela login. Pastikan WebView2 Runtime terpasang.\n" + ex.Message);
                Close();
            }
        };
    }

    private static void Release(WebView2 view)
    {
        try { view.Dispose(); }
        catch (Exception ex) { Logger.Warn("WebView2 cleanup failed: " + ex.GetType().Name); }
    }

    private async System.Threading.Tasks.Task Attach(WebView2 view)
    {
        await view.EnsureCoreWebView2Async(_env);
        var core = view.CoreWebView2;
        core.AddWebResourceRequestedFilter("https://apim-bm7*", CoreWebView2WebResourceContext.All);
        core.AddWebResourceRequestedFilter("https://func-bm7*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += OnRequest;
        // LMS terbuka di tab baru: buka di jendela sendiri supaya tetap terpantau.
        core.NewWindowRequested += async (_, e) =>
        {
            var deferral = e.GetDeferral();
            try
            {
                var popupView = new WebView2();
                _popups.Add(popupView);
                var popup = new Window { Title = Title, Width = 1100, Height = 760, Content = popupView, Owner = this };
                popup.Show();
                await Attach(popupView);
                e.NewWindow = popupView.CoreWebView2;
                e.Handled = true;
            }
            catch (Exception ex) { Logger.Warn("Popup failed: " + ex.Message); }
            finally { deferral.Complete(); }
        };
    }

    private void OnRequest(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var h = e.Request.Headers;
        if (_done || !h.Contains("authorization") || !h.Contains("roleid")) return;
        if (!h.GetHeader("authorization").StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return;
        var found = new Dictionary<string, string>();
        foreach (var name in Keep)
            if (h.Contains(name)) found[name] = h.GetHeader(name);
        CampusSync.SaveSession(found);
        Logger.Info("BINUS login tertangkap: " + new Uri(e.Request.Uri).Host);
        _done = true;
        Dispatcher.BeginInvoke((Action)Close);
    }
}
