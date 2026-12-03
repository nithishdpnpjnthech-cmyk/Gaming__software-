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

    public HeartbeatDto CollectTelemetry(Guid deviceId, string agentVersion)
    {
        var nics = GetNetworkInterfaces();
        double? ramUsage = GetRamUsagePercent();
        double? diskUsage = GetPrimaryDiskUsagePercent();

        return new HeartbeatDto
        {
            DeviceId = deviceId,
            AgentVersion = agentVersion,
            PowerState = "ON",
            CpuUsagePercent = null,
            RamUsagePercent = ramUsage.HasValue ? Math.Round(ramUsage.Value, 1) : null,
            DiskUsagePercent = diskUsage.HasValue ? Math.Round(diskUsage.Value, 1) : null,
            NetworkInterfaces = nics
        };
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
