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

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhOpenQuery(string? szDataSource, IntPtr dwUserData, out IntPtr phQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhAddEnglishCounter(IntPtr hQuery, string szFullCounterPath, IntPtr dwUserData, out IntPtr phCounter);

    [DllImport("pdh.dll")]
    private static extern int PdhCollectQueryData(IntPtr hQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhGetFormattedCounterArray(IntPtr hCounter, uint dwFormat, ref uint lpdwBufferSize, ref uint lpdwItemCount, IntPtr ItemBuffer);

    [DllImport("pdh.dll")]
    private static extern int PdhCloseQuery(IntPtr hQuery);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PDH_FMT_COUNTERVALUE_ITEM
    {
        public IntPtr szName;
        public uint CStatus;
        public double doubleValue;
    }

    private const uint PdhFmtDouble = 0x00000200;
    private const int PdhMoreData = unchecked((int)0x800007D2);

    private readonly object _cpuGate = new();
    private readonly object _gpuGate = new();
    private IntPtr _gpuQuery;
    private IntPtr _gpuCounter;
    private bool _hasGpuBaseline;
    private bool _gpuCountersUnavailable;
    private readonly object _tempGate = new();
    private IntPtr _tempQuery;
    private IntPtr _tempCounter;
    private bool _tempCountersUnavailable;
    private static readonly string? CachedCpuModel = ReadCpuModel();
    private static readonly string CachedWindowsVersion = ReadWindowsVersion();
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasCpuBaseline;

    public HeartbeatDto CollectTelemetry(Guid deviceId, string agentVersion)
    {
        var nics = GetNetworkInterfaces();
        double? cpuUsage = GetCpuUsagePercent();
        var (ramUsage, ramTotalMb) = GetMemoryMetrics();
        double? diskUsage = GetPrimaryDiskUsagePercent();
        string? gpuName = GetPrimaryGpuName();
        double? gpuUsage = GetGpuUsagePercent();
        double? cpuTempC = GetAcpiTemperatureCelsius();

        return new HeartbeatDto
        {
            DeviceId = deviceId,
            AgentVersion = agentVersion,
            PowerState = "ON",
            CpuUsagePercent = cpuUsage.HasValue ? Math.Round(cpuUsage.Value, 1) : null,
            CpuModel = CachedCpuModel,
            RamUsagePercent = ramUsage.HasValue ? Math.Round(ramUsage.Value, 1) : null,
            RamTotalMb = ramTotalMb,
            DiskUsagePercent = diskUsage.HasValue ? Math.Round(diskUsage.Value, 1) : null,
            GpuName = gpuName,
            GpuUsagePercent = gpuUsage.HasValue ? Math.Round(gpuUsage.Value, 1) : null,
            CpuTemperatureCelsius = cpuTempC.HasValue ? Math.Round(cpuTempC.Value, 1) : null,
            GpuTemperatureCelsius = null, // Only reported when an authentic driver sensor is available
            WindowsVersion = CachedWindowsVersion,
            UptimeSeconds = Environment.TickCount64 / 1000,
            NetworkConnected = nics.Any(n => !string.IsNullOrWhiteSpace(n.IpAddress)),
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

    private double? GetGpuUsagePercent()
    {
        if (!OperatingSystem.IsWindows()) return null;

        lock (_gpuGate)
        {
            if (_gpuCountersUnavailable) return null;
            try
            {
                if (_gpuQuery == IntPtr.Zero)
                {
                    if (PdhOpenQuery(null, IntPtr.Zero, out _gpuQuery) != 0 ||
                        PdhAddEnglishCounter(_gpuQuery, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out _gpuCounter) != 0 ||
                        PdhCollectQueryData(_gpuQuery) != 0)
                    {
                        DisableGpuCountersUnsafe();
                        return null;
                    }
                    _hasGpuBaseline = true;
                    return null;
                }

                if (!_hasGpuBaseline)
                {
                    _hasGpuBaseline = true;
                    PdhCollectQueryData(_gpuQuery);
                    return null;
                }

                if (PdhCollectQueryData(_gpuQuery) != 0)
                    return null;

                uint bufferSize = 0;
                uint itemCount = 0;
                int status = PdhGetFormattedCounterArray(_gpuCounter, PdhFmtDouble, ref bufferSize, ref itemCount, IntPtr.Zero);
                if (status != PdhMoreData || bufferSize == 0 || itemCount == 0)
                    return null;

                var buffer = Marshal.AllocHGlobal((int)bufferSize);
                try
                {
                    status = PdhGetFormattedCounterArray(_gpuCounter, PdhFmtDouble, ref bufferSize, ref itemCount, buffer);
                    if (status != 0) return null;

                    int itemSize = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM>();
                    var samples = new List<(string? Name, double Value)>();
                    for (int i = 0; i < itemCount; i++)
                    {
                        var item = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM>(IntPtr.Add(buffer, i * itemSize));
                        if (item.CStatus != 0) continue;
                        string? name = Marshal.PtrToStringUni(item.szName);
                        samples.Add((name, item.doubleValue));
                    }

                    return AggregateGpuSamples(samples);
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            catch
            {
                DisableGpuCountersUnsafe();
                return null;
            }
        }
    }

    private void DisableGpuCountersUnsafe()
    {
        _gpuCountersUnavailable = true;
        if (_gpuQuery != IntPtr.Zero)
        {
            try { PdhCloseQuery(_gpuQuery); } catch { }
            _gpuQuery = IntPtr.Zero;
            _gpuCounter = IntPtr.Zero;
        }
    }

    internal static double? AggregateGpuSamples(IEnumerable<(string? Name, double Value)> samples)
    {
        var valid = samples
            .Where(s => !double.IsNaN(s.Value) && !double.IsInfinity(s.Value) && s.Value >= 0)
            .ToList();
        if (valid.Count == 0) return null;

        // Group utilization by GPU engine type (3D, VideoDecode, Copy, etc.) and report peak active engine load
        var engineTotals = valid
            .GroupBy(s =>
            {
                var name = s.Name ?? string.Empty;
                int idx = name.IndexOf("engtype_", StringComparison.OrdinalIgnoreCase);
                return idx >= 0 ? name[idx..] : "default";
            }, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.Sum(x => x.Value))
            .ToList();

        double peak = engineTotals.Count > 0 ? engineTotals.Max() : 0.0;
        return Math.Clamp(peak, 0.0, 100.0);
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

    private static (double? UsagePercent, long? TotalMb) GetMemoryMetrics()
    {
        try
        {
            var mem = new MEMORYSTATUSEX();
            if (GlobalMemoryStatusEx(mem))
            {
                long totalMb = (long)(mem.ullTotalPhys / (1024UL * 1024UL));
                return (mem.dwMemoryLoad, totalMb > 0 ? totalMb : null);
            }
        }
        catch { }
        return (null, null);
    }

    private static string? ReadCpuModel()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            var name = key?.GetValue("ProcessorNameString") as string;
            return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        }
        catch { return null; }
    }

    private static string ReadWindowsVersion()
    {
        if (!OperatingSystem.IsWindows()) return Environment.OSVersion.VersionString;
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            var product = key?.GetValue("ProductName") as string;
            var displayVersion = key?.GetValue("DisplayVersion") as string;
            var build = key?.GetValue("CurrentBuildNumber") as string;
            if (!string.IsNullOrWhiteSpace(product))
            {
                var suffix = !string.IsNullOrWhiteSpace(displayVersion) ? $" {displayVersion}" : "";
                var buildPart = !string.IsNullOrWhiteSpace(build) ? $" (Build {build})" : "";
                return $"{product.Trim()}{suffix}{buildPart}";
            }
        }
        catch { }
        return Environment.OSVersion.VersionString;
    }

    private double? GetAcpiTemperatureCelsius()
    {
        if (!OperatingSystem.IsWindows()) return null;

        lock (_tempGate)
        {
            if (_tempCountersUnavailable) return null;
            try
            {
                if (_tempQuery == IntPtr.Zero)
                {
                    if (PdhOpenQuery(null, IntPtr.Zero, out _tempQuery) != 0 ||
                        PdhAddEnglishCounter(_tempQuery, @"\Thermal Zone Information(*)\Temperature", IntPtr.Zero, out _tempCounter) != 0 ||
                        PdhCollectQueryData(_tempQuery) != 0)
                    {
                        DisableTempCountersUnsafe();
                        return null;
                    }
                }
                else if (PdhCollectQueryData(_tempQuery) != 0)
                {
                    return null;
                }

                uint bufferSize = 0;
                uint itemCount = 0;
                int status = PdhGetFormattedCounterArray(_tempCounter, PdhFmtDouble, ref bufferSize, ref itemCount, IntPtr.Zero);
                if (status != PdhMoreData || bufferSize == 0 || itemCount == 0)
                    return null;

                var buffer = Marshal.AllocHGlobal((int)bufferSize);
                try
                {
                    if (PdhGetFormattedCounterArray(_tempCounter, PdhFmtDouble, ref bufferSize, ref itemCount, buffer) != 0)
                        return null;

                    int itemSize = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM>();
                    double? hottestCelsius = null;
                    for (int i = 0; i < itemCount; i++)
                    {
                        var item = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM>(IntPtr.Add(buffer, i * itemSize));
                        if (item.CStatus != 0 || double.IsNaN(item.doubleValue) || double.IsInfinity(item.doubleValue)) continue;
                        // Windows Thermal Zone Information reports Kelvin (typically ~273-380 K) or tenths of Kelvin.
                        double c = item.doubleValue > 1000 ? (item.doubleValue / 10.0) - 273.15
                            : item.doubleValue > 150 ? item.doubleValue - 273.15
                            : item.doubleValue;
                        if (c is >= 5 and <= 125 && (!hottestCelsius.HasValue || c > hottestCelsius.Value))
                            hottestCelsius = c;
                    }
                    return hottestCelsius;
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            catch
            {
                DisableTempCountersUnsafe();
                return null;
            }
        }
    }

    private void DisableTempCountersUnsafe()
    {
        _tempCountersUnavailable = true;
        if (_tempQuery != IntPtr.Zero)
        {
            try { PdhCloseQuery(_tempQuery); } catch { }
            _tempQuery = IntPtr.Zero;
            _tempCounter = IntPtr.Zero;
        }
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
