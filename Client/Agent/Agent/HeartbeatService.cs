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

    /// <summary>The server's status for the most recent rejected heartbeat (for example SUPERSEDED or INVALID), or null.</summary>
    string? LastRejectionStatus => null;
}

public sealed class HeartbeatService(
    IHardwareMonitor hardwareMonitor,
    ILockScreenIpcServer ipcServer,
    ILogger<HeartbeatService> logger) : IHeartbeatService
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _connectionId;
    private long _sequence;
    private volatile string? _lastRejectionStatus;

    public string? LastRejectionStatus => _lastRejectionStatus;

    internal static DateTimeOffset? LatestExpiry(DateTimeOffset? first, DateTimeOffset? second) =>
        first is null ? second : second is null ? first : first > second ? first : second;

    /// <summary>Operator-facing explanation of a server heartbeat status. Kept here so the log and tests agree.</summary>
    internal static string DescribeRejection(string? status) => status switch
    {
        "SUPERSEDED" => "another connection using this PC's device identity replaced this one on the server. " +
            "Check that only one GamingCafe Client Agent runs on this PC (the GamingCafeClientAgent service) and that no other PC uses a copy of its identity",
        "STALE_SEQUENCE" => "the server already processed a newer heartbeat on this connection",
        "INVALID_SEQUENCE" => "the heartbeat did not belong to this connection",
        "INVALID" => "the server rejected the heartbeat contents (telemetry outside the accepted ranges)",
        "UNAUTHORIZED" => "the device credential is no longer approved or does not match this device",
        null or "" => "no status was returned (connection closed or timed out)",
        _ => "status " + status
    };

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
            // Local emergency maintenance and administrator-requested maintenance both keep the station open.
            heartbeat.MaintenanceExpiresAtUtc = LatestExpiry(maintenance?.ExpiresAtUtc, ipcServer.RemoteMaintenanceExpiresAtUtc);
            heartbeat.ConnectionId = connectionId;
            heartbeat.SequenceNumber = checked(++_sequence);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var ack = await connection.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", heartbeat, timeout.Token);
            bool accepted = AgentWorkerService.IsAcceptedHeartbeat(heartbeat.SequenceNumber, ack);
            _lastRejectionStatus = accepted ? null
                : ack is { Accepted: true } ? "SEQUENCE_MISMATCH"
                : string.IsNullOrWhiteSpace(ack?.Status) ? "NO_STATUS" : ack.Status.Trim().ToUpperInvariant();
            if (!accepted)
                logger.LogWarning("Heartbeat {Sequence} on connection {ConnectionId} was rejected by the server: {Status} ({Reason}).",
                    heartbeat.SequenceNumber, connectionId, _lastRejectionStatus, DescribeRejection(_lastRejectionStatus));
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
