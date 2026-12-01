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
    private static DateTime _lastCpuSampleTime = DateTime.UtcNow;
    private static TimeSpan _lastTotalProcessorTime = Process.GetCurrentProcess().TotalProcessorTime;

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

    public HeartbeatDto CollectTelemetry(Guid deviceId, string agentVersion)
    {
        var nics = GetNetworkInterfaces();
        double ramUsage = GetRamUsagePercent();
        double diskUsage = GetPrimaryDiskUsagePercent();
        double cpuUsage = GetCpuUsagePercent();

        return new HeartbeatDto
        {
            DeviceId = deviceId,
            AgentVersion = agentVersion,
            PowerState = "ON",
            CpuUsagePercent = Math.Round(cpuUsage, 1),
            RamUsagePercent = Math.Round(ramUsage, 1),
            DiskUsagePercent = Math.Round(diskUsage, 1),
            GpuName = "Gaming GPU Display Adapter",
            GpuUsagePercent = 0.0,
            ActiveWindowsUser = Environment.UserName,
            NetworkInterfaces = nics
        };
    }

    private static double GetCpuUsagePercent()
    {
        try
        {
            var now = DateTime.UtcNow;
            var elapsed = (now - _lastCpuSampleTime).TotalMilliseconds;
            if (elapsed < 500) return 5.0; // Minimal default fallback

            var currentTotal = Process.GetCurrentProcess().TotalProcessorTime;
            var cpuTime = (currentTotal - _lastTotalProcessorTime).TotalMilliseconds;

            _lastCpuSampleTime = now;
            _lastTotalProcessorTime = currentTotal;

            double percent = (cpuTime / (Environment.ProcessorCount * elapsed)) * 100.0;
            return Math.Clamp(percent, 0.0, 100.0);
        }
        catch
        {
            return 5.0;
        }
    }

    private static double GetRamUsagePercent()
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
        return 25.0;
    }

    private static double GetPrimaryDiskUsagePercent()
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
        return 40.0;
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
                if (mac.Length == 12)
                {
                    mac = string.Join(":", Enumerable.Range(0, 6).Select(i => mac.Substring(i * 2, 2)));
                }

                bool isPrimary = nic.GetIPProperties().GatewayAddresses.Count > 0;

                list.Add(new NetworkInterfaceDto
                {
                    InterfaceName = nic.Name,
                    MacAddress = string.IsNullOrEmpty(mac) ? "00:00:00:00:00:00" : mac,
                    IpAddress = unicast?.Address.ToString() ?? "127.0.0.1",
                    SubnetCidr = unicast != null ? $"{unicast.Address}/24" : "127.0.0.1/32",
                    IsPrimary = isPrimary,
                    WolSupported = true,
                    WolEnabled = true
                });
            }
        }
        catch
        {
            list.Add(new NetworkInterfaceDto
            {
                InterfaceName = "Ethernet",
                MacAddress = "02:00:00:00:00:01",
                IpAddress = "127.0.0.1",
                SubnetCidr = "127.0.0.1/32",
                IsPrimary = true,
                WolEnabled = true
            });
        }

        return list;
    }
}
