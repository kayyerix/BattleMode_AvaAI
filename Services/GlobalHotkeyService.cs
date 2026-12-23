using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace BattleMode.Services;

/// <summary>Global hotkeys, held for as long as the app runs.</summary>
public sealed class GlobalHotkeyService : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr h, int id);

    private readonly Dictionary<int, Action> _actions = new();
    private HwndSource? _source;
    private int _nextId = 1;

    /// <summary>Registers e.g. "Ctrl+Alt+B". Returns false if invalid or already taken.</summary>
    public bool Bind(string combo, Action action)
    {
        uint mods = 0x4000; // no auto-repeat
        var key = Key.None;
        foreach (var part in combo.Split('+', StringSplitOptions.TrimEntries))
        {
            switch (part.ToUpperInvariant())
            {
                case "ALT": mods |= 1; break;
                case "CTRL": mods |= 2; break;
                case "SHIFT": mods |= 4; break;
                case "WIN": mods |= 8; break;
                default: if (!Enum.TryParse(part, true, out key)) return false; break;
            }
        }
        if (key == Key.None) return false;

        _source ??= CreateWindow();
        int id = _nextId++;
        if (!RegisterHotKey(_source.Handle, id, mods, (uint)KeyInterop.VirtualKeyFromKey(key)))
        {
            Logger.Warn($"Hotkey {combo} failed (Win32 error {Marshal.GetLastWin32Error()}).");
            return false;
        }
        _actions[id] = action;
        Logger.Info($"Hotkey {combo} registered.");
        return true;
    }

    private HwndSource CreateWindow()
    {
        var source = new HwndSource(new HwndSourceParameters("BattleModeHotkeyWindow")
            { ParentWindow = new IntPtr(-3), Width = 0, Height = 0, WindowStyle = 0 });
        source.AddHook(WndProc);
        return source;
    }

    private IntPtr WndProc(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == 0x0312 && _actions.TryGetValue(w.ToInt32(), out var action))
        {
            handled = true;
            Logger.Info("Hotkey pressed.");
            action();
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_source == null) return;
        foreach (var id in _actions.Keys) UnregisterHotKey(_source.Handle, id);
        _actions.Clear();
        _source.Dispose();
        _source = null;
    }
}
