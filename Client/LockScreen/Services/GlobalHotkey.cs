using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace GamingCafe.LockScreen.Services;

/// <summary>A system-wide shortcut (RegisterHotKey) on one window handle; re-registering replaces the previous one.</summary>
public sealed class GlobalHotkey : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const int Id = 0x4743; // "GC"
    private readonly HwndSource _source;
    private readonly Action _pressed;
    private bool _registered;

    public GlobalHotkey(HwndSource source, Action pressed)
    {
        _source = source;
        _pressed = pressed;
        _source.AddHook(Hook);
    }

    /// <summary>Registers e.g. "Ctrl+Shift+G". Returns false when it is invalid or another program already owns it.</summary>
    public bool Register(string shortcut)
    {
        Unregister();
        if (!TryTranslate(shortcut, out var modifiers, out var key)) return false;
        _registered = RegisterHotKey(_source.Handle, Id, modifiers | 0x4000 /* MOD_NOREPEAT */, key);
        return _registered;
    }

    public static bool TryTranslate(string shortcut, out uint modifiers, out uint virtualKey)
    {
        modifiers = 0; virtualKey = 0;
        if (!GamingCafe.Shared.DTOs.TimerSettingsRules.TryParseShortcut(shortcut, out IReadOnlyList<string> mods, out var key)) return false;
        foreach (var m in mods)
            modifiers |= m switch { "Alt" => 0x1u, "Ctrl" => 0x2u, "Shift" => 0x4u, "Win" => 0x8u, _ => 0u };
        virtualKey = key.Length == 1 ? key[0] : (uint)(0x70 + int.Parse(key[1..]) - 1); // A-Z/0-9 are their ASCII codes; F1 = 0x70
        return true;
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == Id) { _pressed(); handled = true; }
        return IntPtr.Zero;
    }

    private void Unregister()
    {
        if (!_registered) return;
        UnregisterHotKey(_source.Handle, Id);
        _registered = false;
    }

    public void Dispose()
    {
        Unregister();
        _source.RemoveHook(Hook);
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
