using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using BattleMode.Services;

namespace BattleMode.Views;

/// <summary>Membuat widget bisa digeser dan mengingat posisinya.</summary>
internal static class WidgetDrag
{
    private sealed record Spot(double Left, double Edge);
    private static string PositionsPath => Path.Combine(ConfigurationService.DataDirectory, "widget_positions.json");

    /// <param name="keepBottom">Untuk widget di bawah layar: tepi bawahnya tetap saat tingginya berubah.</param>
    public static void Attach(Window window, string key, bool keepBottom = false)
    {
        double edge = keepBottom ? SystemParameters.WorkArea.Bottom - 24 : window.Top;
        if (Load().TryGetValue(key, out var spot) && OnScreen(spot))
        {
            window.Left = spot.Left;
            edge = spot.Edge;
            if (!keepBottom) window.Top = edge;
        }
        if (keepBottom) window.SizeChanged += (_, _) => window.Top = edge - window.ActualHeight;

        // handledEventsToo: ScrollViewer menandai klik sebagai "sudah ditangani".
        window.AddHandler(UIElement.MouseLeftButtonDownEvent, new MouseButtonEventHandler((_, e) =>
        {
            if (e.ButtonState != MouseButtonState.Pressed || IsInput(e.OriginalSource as DependencyObject)) return;
            double left = window.Left, top = window.Top;
            window.DragMove(); // selesai saat tombol mouse dilepas
            if (window.Left == left && window.Top == top) return;
            edge = keepBottom ? window.Top + window.ActualHeight : window.Top;
            Save(key, new Spot(window.Left, edge));
        }), true);
    }

    /// <summary>Kotak teks dan scrollbar tetap berfungsi normal.</summary>
    private static bool IsInput(DependencyObject? d)
    {
        while (d != null)
        {
            if (d is TextBoxBase or ScrollBar or ButtonBase or FrameworkElement { Tag: "pill" }) return true;
            d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    private static bool OnScreen(Spot s) =>
        s.Left > SystemParameters.VirtualScreenLeft - 180 &&
        s.Left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 60 &&
        s.Edge > SystemParameters.VirtualScreenTop - 10 &&
        s.Edge < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight + 10;

    private static Dictionary<string, Spot> Load()
    {
        try
        {
            if (File.Exists(PositionsPath))
                return JsonSerializer.Deserialize<Dictionary<string, Spot>>(File.ReadAllText(PositionsPath)) ?? new();
        }
        catch (Exception ex) { Logger.Warn("Widget positions unreadable: " + ex.GetType().Name); }
        return new();
    }

    private static void Save(string key, Spot spot)
    {
        try
        {
            var all = Load();
            all[key] = spot;
            Directory.CreateDirectory(ConfigurationService.DataDirectory);
            File.WriteAllText(PositionsPath, JsonSerializer.Serialize(all));
        }
        catch (Exception ex) { Logger.Warn("Widget position not saved: " + ex.GetType().Name); }
    }
}
