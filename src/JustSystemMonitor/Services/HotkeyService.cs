using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using JustSystemMonitor.Models;

namespace JustSystemMonitor.Services;

/// <summary>
/// Registers and handles global Win32 hotkeys so shortcuts work even while gaming.
/// </summary>
public sealed class HotkeyService : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModNoRepeat = 0x4000;

    private readonly Dictionary<int, string> _idToAction = new();
    private HwndSource? _hwndSource;
    private int _nextId = 100;

    public event Action<string>? HotkeyPressed;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public void Initialize()
    {
        if (_hwndSource is not null) return;
        var parameters = new HwndSourceParameters("JustSystemMonitor_HotkeySink")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };
        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);
    }

    public void ApplyBindings(IEnumerable<HotkeyBinding> bindings)
    {
        Initialize();
        UnregisterAll();

        if (_hwndSource is null) return;

        foreach (var b in bindings)
        {
            if (b.IsEmpty || string.IsNullOrWhiteSpace(b.ActionId)) continue;
            uint mods = ModNoRepeat;
            if (b.Alt) mods |= ModAlt;
            if (b.Ctrl) mods |= ModControl;
            if (b.Shift) mods |= ModShift;

            int id = _nextId++;
            if (RegisterHotKey(_hwndSource.Handle, id, mods, (uint)b.VirtualKey))
            {
                _idToAction[id] = b.ActionId;
            }
        }
    }

    public static bool TryExtractKeyCombo(KeyEventArgs e, out bool ctrl, out bool alt, out bool shift, out int vk)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            ctrl = alt = shift = false;
            vk = 0;
            return false;
        }

        ModifierKeys mods = Keyboard.Modifiers;
        ctrl = (mods & ModifierKeys.Control) != 0;
        alt = (mods & ModifierKeys.Alt) != 0;
        shift = (mods & ModifierKeys.Shift) != 0;
        vk = KeyInterop.VirtualKeyFromKey(key);
        return vk != 0;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey)
        {
            int id = wParam.ToInt32();
            if (_idToAction.TryGetValue(id, out string? action))
            {
                HotkeyPressed?.Invoke(action);
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    private void UnregisterAll()
    {
        if (_hwndSource is null) return;
        foreach (int id in _idToAction.Keys)
        {
            UnregisterHotKey(_hwndSource.Handle, id);
        }
        _idToAction.Clear();
    }

    public void Dispose()
    {
        UnregisterAll();
        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource.Dispose();
            _hwndSource = null;
        }
    }
}
