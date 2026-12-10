using System;
using System.Threading;
using System.Threading.Tasks;
using GamingCafe.ClientAgent.Hardware;
using GamingCafe.ClientAgent.LockScreen;
using GamingCafe.ClientAgent.Security;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;

namespace GamingCafe.ClientAgent.Agent;

public interface IHeartbeatService
{
    Task<bool> SendHeartbeatAsync(HubConnection connection, Guid deviceId, string agentVersion, MaintenanceAccess? maintenance, CancellationToken ct);
}

public sealed class HeartbeatService(
    IHardwareMonitor hardwareMonitor,
    ILockScreenIpcServer ipcServer,
    ILogger<HeartbeatService> logger) : IHeartbeatService
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _connectionId;
    private long _sequence;

    public async Task<bool> SendHeartbeatAsync(
        HubConnection connection,
        Guid deviceId,
        string agentVersion,
        MaintenanceAccess? maintenance,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var connectionId = connection.ConnectionId;
            if (connection.State != HubConnectionState.Connected || string.IsNullOrWhiteSpace(connectionId))
                return false;

            if (_connectionId != connectionId)
            {
                _connectionId = connectionId;
                _sequence = 0;
            }

            var heartbeat = hardwareMonitor.CollectTelemetry(deviceId, agentVersion);
            heartbeat.MaintenanceExpiresAtUtc = maintenance?.ExpiresAtUtc;
            heartbeat.ConnectionId = connectionId;
            heartbeat.SequenceNumber = checked(++_sequence);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var ack = await connection.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", heartbeat, timeout.Token);
            bool accepted = AgentWorkerService.IsAcceptedHeartbeat(heartbeat.SequenceNumber, ack);
            if (accepted)
            {
                try { await connection.InvokeAsync("ReportKioskState", ipcServer.GetObservation().State, timeout.Token); }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                { logger.LogWarning("Unable to report current LockScreen observation: {ErrorType}", ex.GetType().Name); }
            }
            return accepted;
        }
        finally
        {
            _gate.Release();
        }
    }
}
