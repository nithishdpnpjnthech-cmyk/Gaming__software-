using System;
using System.Threading;
using System.Threading.Tasks;
using GamingCafe.ClientAgent.Communication;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;

namespace GamingCafe.ClientAgent.Commands;

public interface ICommandRouterService
{
    Task HandleCommandAsync(
        HubConnection connection,
        DeviceCommandDto command,
        Func<string?> tokenProvider,
        Func<HubConnection, bool> isCurrentConnection,
        CancellationToken ct);

    Task HandleCompletionLockAsync(
        HubConnection connection,
        SessionCompletionLockDto command,
        Func<HubConnection, SessionCompletionLockDto, CancellationToken, Task<CommandAckDto>> executeCompletionLock,
        Func<string?> tokenProvider,
        Func<HubConnection, bool> isCurrentConnection,
        CancellationToken ct);

    Task ReplayPendingAcknowledgementsAsync(
        HubConnection connection,
        Guid deviceId,
        Func<HubConnection, SessionCompletionLockDto, CommandAckDto, CancellationToken, Task<CommandAckDto?>> revalidateCompletionLock,
        Func<string?> tokenProvider,
        CancellationToken ct);

    Task RequestCommandReplayAsync(HubConnection connection, CancellationToken ct);
}

public sealed class CommandRouterService(
    CommandJournal commandJournal,
    ICommandExecutor commandExecutor,
    IApiClient apiClient,
    ILogger<CommandRouterService> logger,
    Updates.UpdateResumeService? updateResume = null) : ICommandRouterService
{
    public async Task HandleCommandAsync(
        HubConnection connection,
        DeviceCommandDto command,
        Func<string?> tokenProvider,
        Func<HubConnection, bool> isCurrentConnection,
        CancellationToken ct)
    {
        logger.LogInformation("Received command {CommandId}: {CommandType} ({Reason})",
            command.CommandId, command.CommandType, command.Reason ?? "no reason");

        if (updateResume?.IsPending(command.CommandId) == true)
        {
            logger.LogInformation("Command {CommandId} is a client update that was running when this Agent restarted; its result is being verified, not repeated.", command.CommandId);
            return;
        }

        try
        {
            var ack = await commandJournal.ExecuteOnceAsync(command, () => commandExecutor.ExecuteCommandAsync(command));
            await DeliverAckAsync(connection, ack, tokenProvider, isCurrentConnection, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to acknowledge command {CommandId}; acknowledgement stays queued for replay.", command.CommandId);
        }
    }

    public async Task HandleCompletionLockAsync(
        HubConnection connection,
        SessionCompletionLockDto command,
        Func<HubConnection, SessionCompletionLockDto, CancellationToken, Task<CommandAckDto>> executeCompletionLock,
        Func<string?> tokenProvider,
        Func<HubConnection, bool> isCurrentConnection,
        CancellationToken ct)
    {
        logger.LogInformation("Received session completion lock command {CommandId} for session {SessionId}.",
            command.CommandId, command.SessionId);

        try
        {
            var ack = await commandJournal.ExecuteCompletionLockOnceAsync(
                command, () => executeCompletionLock(connection, command, ct));
            await DeliverAckAsync(connection, ack, tokenProvider, isCurrentConnection, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to handle session completion lock {CommandId}; retrying cleanly.", command.CommandId);
        }
    }

    public async Task ReplayPendingAcknowledgementsAsync(
        HubConnection connection,
        Guid deviceId,
        Func<HubConnection, SessionCompletionLockDto, CommandAckDto, CancellationToken, Task<CommandAckDto?>> revalidateCompletionLock,
        Func<string?> tokenProvider,
        CancellationToken ct)
    {
        var pending = await commandJournal.GetPendingAcknowledgementsAsync(deviceId);
        foreach (var entry in pending)
        {
            if (ct.IsCancellationRequested || connection.State != HubConnectionState.Connected)
                break;

            CommandAckDto? ack = entry.Result;
            if (entry.SessionId is Guid sessionId && sessionId != Guid.Empty && entry.DeviceRevision is long rev && rev > 0)
            {
                var completionDto = new SessionCompletionLockDto
                {
                    CommandId = entry.CommandId,
                    DeviceId = entry.DeviceId,
                    CommandType = entry.CommandType,
                    Reason = entry.Reason,
                    ExpiresAtUtc = entry.ExpiresAtUtc,
                    SessionId = sessionId,
                    DeviceRevision = rev,
                    SessionRevision = entry.SessionRevision
                };
                if (ack != null)
                {
                    ack = await revalidateCompletionLock(connection, completionDto, ack, ct);
                }
            }

            if (ack == null) continue;

            try
            {
                if (connection.State == HubConnectionState.Connected)
                {
                    await connection.InvokeAsync("AcknowledgeCommand", ack, ct);
                    await commandJournal.MarkAcknowledgedAsync(ack.CommandId);
                }
                else if (tokenProvider() is { } token && await apiClient.AcknowledgeCommandAsync(ack, token, ct))
                {
                    await commandJournal.MarkAcknowledgedAsync(ack.CommandId);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to replay pending command acknowledgement {CommandId}.", ack.CommandId);
            }
        }
    }

    public async Task RequestCommandReplayAsync(HubConnection connection, CancellationToken ct)
    {
        try
        {
            await connection.InvokeAsync("ReplayOutstandingCommands", ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not request outstanding commands.");
        }
    }

    private async Task DeliverAckAsync(
        HubConnection connection,
        CommandAckDto ack,
        Func<string?> tokenProvider,
        Func<HubConnection, bool> isCurrentConnection,
        CancellationToken ct)
    {
        if (isCurrentConnection(connection) && connection.State == HubConnectionState.Connected)
        {
            await connection.InvokeAsync("AcknowledgeCommand", ack, ct);
            await commandJournal.MarkAcknowledgedAsync(ack.CommandId);
            return;
        }

        if (tokenProvider() is { } token && await apiClient.AcknowledgeCommandAsync(ack, token, ct))
        {
            await commandJournal.MarkAcknowledgedAsync(ack.CommandId);
        }
    }
}
