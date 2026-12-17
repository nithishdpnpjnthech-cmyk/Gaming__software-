using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GamingCafe.LockScreen.Services;

/// <summary>
/// A WH_KEYBOARD_LL hook that applies <see cref="KeyboardLockdownPolicy"/> while <see cref="Enforce"/> is true.
/// It must be created on the UI thread (the hook is serviced by that thread's message loop). The callback only reads a
/// flag and a pure policy, so it never waits on the UI: Windows silently drops a low-level hook whose callback is slow.
/// Windows can also drop a hook for other reasons without telling the owner, so <see cref="Tick"/> re-installs it
/// every <see cref="ReinstallEverySeconds"/> seconds.
/// </summary>
public sealed class KeyboardLockdownHook : IDisposable
{
    public const int ReinstallEverySeconds = 15;

    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100, WmKeyUp = 0x0101, WmSysKeyDown = 0x0104, WmSysKeyUp = 0x0105;
    private const uint LlkhfAltDown = 0x20, LlkhfInjected = 0x10;
    private const int VkControl = 0x11;

    private delegate IntPtr LowLevelKeyboardProc(int code, IntPtr wParam, IntPtr lParam);

    private readonly LowLevelKeyboardProc _proc;   // kept in a field so the delegate is not collected while installed
    private IntPtr _hook = IntPtr.Zero;
    private volatile bool _enforce;
    private int _seconds;

    public KeyboardLockdownHook() => _proc = Callback;

    public bool Enforce { get => _enforce; set => _enforce = value; }
    public bool IsInstalled => _hook != IntPtr.Zero;

    public bool Install()
    {
        if (_hook != IntPtr.Zero) return true;
        using var module = Process.GetCurrentProcess().MainModule;
        _hook = SetWindowsHookEx(WhKeyboardLl, _proc, GetModuleHandle(module?.ModuleName), 0);
        return _hook != IntPtr.Zero;
    }

    /// <summary>Call once a second from the UI timer.</summary>
    public void Tick()
    {
        if (++_seconds < ReinstallEverySeconds) return;
        _seconds = 0;
        Uninstall();
        Install();
    }

    private IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (code >= 0 && _enforce)
            {
                int message = wParam.ToInt32();
                if (message is WmKeyDown or WmKeyUp or WmSysKeyDown or WmSysKeyUp)
                {
                    var data = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
                    // Keys sent by software (including our own) are left alone; only physical keys are filtered.
                    if ((data.Flags & LlkhfInjected) == 0 &&
                        KeyboardLockdownPolicy.ShouldBlock(data.VkCode, (data.Flags & LlkhfAltDown) != 0, (GetAsyncKeyState(VkControl) & 0x8000) != 0))
                        return (IntPtr)1;   // key-down AND key-up: a lone Win key-up would still open Start
                }
            }
        }
        catch
        {
            // A hook callback must never throw: fall through and let the key pass.
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private void Uninstall()
    {
        if (_hook == IntPtr.Zero) return;
        UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    public void Dispose() => Uninstall();

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        public uint VkCode;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr GetModuleHandle(string? lpModuleName);
}
