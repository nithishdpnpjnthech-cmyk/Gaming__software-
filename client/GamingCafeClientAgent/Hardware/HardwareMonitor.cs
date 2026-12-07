using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.ClientAgent.Hardware;

public interface IHardwareMonitor
{
    HeartbeatDto CollectTelemetry(Guid deviceId, string agentVersion);
    List<NetworkInterfaceDto> GetNetworkInterfaces();
}

public class HardwareMonitor : IHardwareMonitor
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private class MEMORYSTATUSEX
    {
        public uint dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME { public uint dwLowDateTime; public uint dwHighDateTime; }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FILETIME lpIdleTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

    private readonly object _cpuGate = new();
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasCpuBaseline;

    public HeartbeatDto CollectTelemetry(Guid deviceId, string agentVersion)
    {
        var nics = GetNetworkInterfaces();
        double? cpuUsage = GetCpuUsagePercent();
        double? ramUsage = GetRamUsagePercent();
        double? diskUsage = GetPrimaryDiskUsagePercent();
        string? gpuName = GetPrimaryGpuName();

        return new HeartbeatDto
        {
            DeviceId = deviceId,
            AgentVersion = agentVersion,
            PowerState = "ON",
            CpuUsagePercent = cpuUsage.HasValue ? Math.Round(cpuUsage.Value, 1) : null,
            RamUsagePercent = ramUsage.HasValue ? Math.Round(ramUsage.Value, 1) : null,
            DiskUsagePercent = diskUsage.HasValue ? Math.Round(diskUsage.Value, 1) : null,
            GpuName = gpuName,
            GpuUsagePercent = null,
            NetworkInterfaces = nics
        };
    }

    private static ulong ToUInt64(FILETIME ft) => ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime;

    private double? GetCpuUsagePercent()
    {
        try
        {
            if (!GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
                return null;

            ulong idle = ToUInt64(idleFt);
            ulong kernel = ToUInt64(kernelFt);
            ulong user = ToUInt64(userFt);

            lock (_cpuGate)
            {
                if (!_hasCpuBaseline)
                {
                    _prevIdle = idle;
                    _prevKernel = kernel;
                    _prevUser = user;
                    _hasCpuBaseline = true;
                    return null;
                }

                ulong idleDelta = idle - _prevIdle;
                ulong kernelDelta = kernel - _prevKernel;
                ulong userDelta = user - _prevUser;
                _prevIdle = idle;
                _prevKernel = kernel;
                _prevUser = user;

                ulong total = kernelDelta + userDelta;
                if (total == 0) return null;
                double busy = total > idleDelta ? total - idleDelta : 0;
                return Math.Clamp((busy / total) * 100.0, 0.0, 100.0);
            }
        }
        catch
        {
            return null;
        }
    }

    private static string? GetPrimaryGpuName()
    {
        try
        {
            var dev = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            if (EnumDisplayDevices(null, 0, ref dev, 0) && !string.IsNullOrWhiteSpace(dev.DeviceString))
                return dev.DeviceString.Trim();
        }
        catch { }
        return null;
    }

    private static double? GetRamUsagePercent()
    {
        try
        {
            var mem = new MEMORYSTATUSEX();
            if (GlobalMemoryStatusEx(mem))
            {
                return mem.dwMemoryLoad;
            }
        }
        catch { }
        return null;
    }

    private static double? GetPrimaryDiskUsagePercent()
    {
        try
        {
            var drive = DriveInfo.GetDrives().FirstOrDefault(d => d.IsReady && d.Name.StartsWith("C", StringComparison.OrdinalIgnoreCase))
                ?? DriveInfo.GetDrives().FirstOrDefault(d => d.IsReady);

            if (drive != null && drive.TotalSize > 0)
            {
                double used = drive.TotalSize - drive.AvailableFreeSpace;
                return (used / drive.TotalSize) * 100.0;
            }
        }
        catch { }
        return null;
    }

    public List<NetworkInterfaceDto> GetNetworkInterfaces()
    {
        var list = new List<NetworkInterfaceDto>();
        try
        {
            var interfaces = NetworkInterface.GetAllNetworkInterfaces()
                .Where(nic => nic.OperationalStatus == OperationalStatus.Up &&
                              nic.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .ToList();

            foreach (var nic in interfaces)
            {
                var ipProps = nic.GetIPProperties();
                var unicast = ipProps.UnicastAddresses
                    .FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork);

                string mac = nic.GetPhysicalAddress().ToString();
                if (mac.Length != 12) continue;
                if (mac.Length == 12)
                {
                    mac = string.Join(":", Enumerable.Range(0, 6).Select(i => mac.Substring(i * 2, 2)));
                }

                bool isPrimary = nic.GetIPProperties().GatewayAddresses.Count > 0;

                list.Add(new NetworkInterfaceDto
                {
                    InterfaceName = nic.Name,
                    MacAddress = mac,
                    IpAddress = unicast?.Address.ToString(),
                    SubnetCidr = unicast != null ? $"{unicast.Address}/{unicast.PrefixLength}" : null,
                    IsPrimary = isPrimary,
                    WolSupported = null,
                    WolEnabled = false
                });
            }
        }
        catch
        {
            // No interface data is preferable to fabricated interface data.
        }

        return list;
    }
}
