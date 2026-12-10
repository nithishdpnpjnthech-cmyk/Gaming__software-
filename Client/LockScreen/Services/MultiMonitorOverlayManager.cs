using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using GamingCafe.LockScreen.Services;
using GamingCafe.LockScreen.ViewModels;

namespace GamingCafe.LockScreen.Services;

public sealed record DisplayMonitorBounds(
    string DeviceName,
    bool IsPrimary,
    double DipLeft,
    double DipTop,
    double DipWidth,
    double DipHeight);

public interface IDisplayMonitorProvider
{
    IReadOnlyList<DisplayMonitorBounds> GetMonitors();
}

public sealed class Win32DisplayMonitorProvider : IDisplayMonitorProvider
{
    private const uint MonitorInfoFlagPrimary = 1;

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref Rect lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MonitorInfoEx lpmi);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public uint cbSize;
        public Rect rcMonitor;
        public Rect rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    public IReadOnlyList<DisplayMonitorBounds> GetMonitors()
    {
        var results = new List<DisplayMonitorBounds>();
        double dpiScale = Math.Max(1.0, GetDpiForSystem() / 96.0);

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref Rect _, IntPtr _) =>
        {
            var info = new MonitorInfoEx { cbSize = (uint)Marshal.SizeOf<MonitorInfoEx>() };
            if (GetMonitorInfoW(hMon, ref info))
            {
                results.Add(new DisplayMonitorBounds(
                    string.IsNullOrWhiteSpace(info.szDevice) ? $"DISPLAY-{results.Count + 1}" : info.szDevice,
                    (info.dwFlags & MonitorInfoFlagPrimary) != 0,
                    info.rcMonitor.Left / dpiScale,
                    info.rcMonitor.Top / dpiScale,
                    Math.Max(1, (info.rcMonitor.Right - info.rcMonitor.Left) / dpiScale),
                    Math.Max(1, (info.rcMonitor.Bottom - info.rcMonitor.Top) / dpiScale)));
            }
            return true;
        }, IntPtr.Zero);

        return results;
    }
}

public sealed class MultiMonitorOverlayManager : IDisposable
{
    private readonly IDisplayMonitorProvider _monitorProvider;
    private readonly Dictionary<string, SecondaryOverlayWindow> _windows = new(StringComparer.OrdinalIgnoreCase);

    public MultiMonitorOverlayManager(IDisplayMonitorProvider? monitorProvider = null)
    {
        _monitorProvider = monitorProvider ?? new Win32DisplayMonitorProvider();
    }

    public static IReadOnlyList<DisplayMonitorBounds> GetTargetSecondaryMonitors(
        IReadOnlyList<DisplayMonitorBounds> monitors,
        bool requiresLockOverlay)
    {
        if (!requiresLockOverlay)
            return [];

        return monitors.Where(m => !m.IsPrimary).ToArray();
    }

    public void Synchronize(bool requiresLockOverlay, string stationName, string heading, string guidance)
    {
        var targets = GetTargetSecondaryMonitors(_monitorProvider.GetMonitors(), requiresLockOverlay);
        var activeKeys = targets.Select(t => t.DeviceName).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var existingKey in _windows.Keys.Where(k => !activeKeys.Contains(k)).ToArray())
        {
            var win = _windows[existingKey];
            _windows.Remove(existingKey);
            win.AllowForceClose();
            win.Close();
        }

        foreach (var target in targets)
        {
            if (!_windows.TryGetValue(target.DeviceName, out var window))
            {
                window = new SecondaryOverlayWindow
                {
                    Left = target.DipLeft,
                    Top = target.DipTop,
                    Width = target.DipWidth,
                    Height = target.DipHeight
                };
                _windows[target.DeviceName] = window;
                window.Show();
            }
            else
            {
                window.Left = target.DipLeft;
                window.Top = target.DipTop;
                window.Width = target.DipWidth;
                window.Height = target.DipHeight;
            }

            window.UpdateStatus(stationName, heading, guidance);
        }
    }

    public void Dispose()
    {
        foreach (var win in _windows.Values.ToArray())
        {
            win.AllowForceClose();
            win.Close();
        }
        _windows.Clear();
    }
}
