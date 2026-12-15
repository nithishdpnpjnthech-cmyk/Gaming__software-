using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;

namespace GamingCafe.ClientAgent.Updates;

/// <summary>Tells the server which stage a remote update has reached. Best effort: a lost report never stops an update.</summary>
public interface IUpdateProgress
{
    Task ReportAsync(Guid commandId, string phase, string? detail, CancellationToken ct = default);
    /// <summary>True while the Agent has a live connection to the server (progress can be reported).</summary>
    bool IsConnected { get; }
}

public sealed class UpdateProgress(ILogger<UpdateProgress> logger) : IUpdateProgress
{
    private volatile HubConnection? _connection;

    /// <summary>Called by the worker whenever it has a live connection to the server.</summary>
    public void Attach(HubConnection? connection) => _connection = connection;

    public bool IsConnected => _connection?.State == HubConnectionState.Connected;

    public async Task ReportAsync(Guid commandId, string phase, string? detail, CancellationToken ct = default)
    {
        var connection = _connection;
        if (connection is null || connection.State != HubConnectionState.Connected)
        {
            logger.LogInformation("Update {CommandId} stage {Phase} reached (not sent: no server connection). {Detail}", commandId, phase, detail);
            return;
        }
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await connection.InvokeAsync("ReportCommandProgress", commandId, phase, detail, timeout.Token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Update {CommandId} stage {Phase} could not be reported.", commandId, phase);
        }
    }
}
