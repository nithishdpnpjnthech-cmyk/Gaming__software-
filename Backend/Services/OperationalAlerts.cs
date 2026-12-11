using System.Collections.Concurrent;
using System.Text.Json;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Shared.Constants;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Services;

/// <summary>
/// Operational alerts (K05.02): a command that is stuck, or a PC whose lock screen is not doing what the
/// server wants. Each kind has a raised event and a resolved event in the existing notification outbox, so
/// delivery, retry and the per-user inbox are the ones every other notification uses.
/// </summary>
internal static class OperationalAlertTypes
{
    public const string CommandStuck = "COMMAND_STUCK";
    public const string KioskStateMismatch = "KIOSK_STATE_MISMATCH";
    public const string KioskCompanionUnresponsive = "KIOSK_COMPANION_UNRESPONSIVE";
    public const string KioskRecoveryFailed = "KIOSK_RECOVERY_FAILED";
    public const string AgentStale = "AGENT_STALE";

    public const string ResolvedSuffix = "_RESOLVED";
    public const string HubMethod = "OperationalAlert";

    public static readonly string[] Raised =
        [CommandStuck, KioskStateMismatch, KioskCompanionUnresponsive, KioskRecoveryFailed, AgentStale];

    public static readonly string[] All = [.. Raised, .. Raised.Select(Resolved)];

    public static string Resolved(string raised) => raised + ResolvedSuffix;
    public static bool IsAlert(string eventType) => Array.IndexOf(All, eventType) >= 0;
}

/// <summary>How long a condition has to last before it is reported. Every value is configurable in seconds.</summary>
internal sealed record OperationalAlertOptions(
    TimeSpan PendingCommandAfter,
    TimeSpan DispatchedCommandAfter,
    TimeSpan AcknowledgedCommandAfter,
    TimeSpan KioskMismatchAfter,
    TimeSpan CompanionUnresponsiveAfter,
    TimeSpan RecoveryFailedAfter,
    TimeSpan AgentStaleAfter,
    TimeSpan ResolveAfter,
    TimeSpan Lookback)
{
    public static OperationalAlertOptions Default { get; } = new(
        PendingCommandAfter: TimeSpan.FromSeconds(60),
        DispatchedCommandAfter: TimeSpan.FromSeconds(90),
        AcknowledgedCommandAfter: TimeSpan.FromSeconds(180),
        KioskMismatchAfter: TimeSpan.FromSeconds(60),
        CompanionUnresponsiveAfter: TimeSpan.FromSeconds(120),
        RecoveryFailedAfter: TimeSpan.FromSeconds(120),
        AgentStaleAfter: TimeSpan.FromMinutes(5),
        // A condition has to stay gone this long before the alert is closed, so a blink does not
        // close and re-open it.
        ResolveAfter: TimeSpan.FromSeconds(30),
        Lookback: TimeSpan.FromDays(30));

    public static OperationalAlertOptions From(Microsoft.Extensions.Configuration.IConfiguration configuration)
    {
        var d = Default;
        TimeSpan Read(string key, TimeSpan fallback) =>
            int.TryParse(configuration[$"OperationalAlerts:{key}"], out var seconds) && seconds is >= 5 and <= 86_400
                ? TimeSpan.FromSeconds(seconds)
                : fallback;
        return new OperationalAlertOptions(
            Read("PendingCommandSeconds", d.PendingCommandAfter),
            Read("DispatchedCommandSeconds", d.DispatchedCommandAfter),
            Read("AcknowledgedCommandSeconds", d.AcknowledgedCommandAfter),
            Read("KioskMismatchSeconds", d.KioskMismatchAfter),
            Read("CompanionUnresponsiveSeconds", d.CompanionUnresponsiveAfter),
            Read("RecoveryFailedSeconds", d.RecoveryFailedAfter),
            Read("AgentStaleSeconds", d.AgentStaleAfter),
            Read("ResolveSeconds", d.ResolveAfter),
            d.Lookback);
    }
}

/// <summary>
/// What the evaluator remembers between runs: when each condition was first seen. It is only used to wait
/// out short blips. Whether an alert is open is always read from the outbox, so a restart never repeats one.
/// </summary>
internal sealed class OperationalAlertState
{
    private readonly ConcurrentDictionary<string, DateTime> _firstSeen = new();
    public DateTime FirstSeen(string key, DateTime now) => _firstSeen.GetOrAdd(key, now);
    public void Forget(string key) => _firstSeen.TryRemove(key, out _);
}

internal static class OperationalAlertEvaluator
{
    private static readonly string[] LiveCommandStatuses = ["PENDING", "DISPATCHED", "ACKNOWLEDGED"];
    private static readonly TimeSpan UnknownOutcomeWindow = TimeSpan.FromHours(24);

    /// <summary>Runs every check once and saves. Returns how many events (raised plus resolved) were queued.</summary>
    public static async Task<int> EvaluateAsync(
        GamingCafeDbContext db, OperationalAlertState state, OperationalAlertOptions options, DateTime now, CancellationToken ct)
    {
        var queued = await EvaluateCommandsAsync(db, state, options, now, ct);
        queued += await EvaluateDevicesAsync(db, state, options, now, ct);
        if (db.ChangeTracker.HasChanges()) await db.SaveChangesAsync(ct);
        return queued;
    }

    // ---- stuck commands --------------------------------------------------------------------------------

    private static async Task<int> EvaluateCommandsAsync(
        GamingCafeDbContext db, OperationalAlertState state, OperationalAlertOptions options, DateTime now, CancellationToken ct)
    {
        var queued = 0;
        var open = await OpenAlertsAsync(db, OperationalAlertTypes.CommandStuck, now - options.Lookback, ct);

        var live = await db.DeviceCommands.AsNoTracking().Include(c => c.Device)
            .Where(c => c.CompletedAt == null && c.ExpiresAt > now && LiveCommandStatuses.Contains(c.CommandStatus))
            .OrderBy(c => c.RequestedAt).Take(500).ToListAsync(ct);
        var unknownSince = now - UnknownOutcomeWindow;
        var unconfirmed = await db.DeviceCommands.AsNoTracking().Include(c => c.Device)
            // A lock that ran out of retries is reported as a lock recovery failure instead: one fault, one alert.
            .Where(c => c.CommandStatus == "UNKNOWN" && c.CompletionSessionId == null && c.CompletedAt != null && c.CompletedAt >= unknownSince)
            .OrderBy(c => c.CompletedAt).Take(200).ToListAsync(ct);

        foreach (var command in live.Concat(unconfirmed))
        {
            var key = $"command-stuck:{command.Id}";
            if (open.ContainsKey(key) || command.Device == null) continue;
            var reason = StuckReason(command, now, options);
            if (reason == null) continue;

            var age = now - (command.DispatchedAt ?? command.RequestedAt);
            var device = command.Device;
            Raise(db, OperationalAlertTypes.CommandStuck, key, device,
                title: $"Command stuck: {command.CommandType} on {device.DeviceCode}",
                message: $"The {command.CommandType} command for {Name(device)} {reason}.",
                extra: new Dictionary<string, object?>
                {
                    ["commandId"] = command.Id,
                    ["commandType"] = command.CommandType,
                    ["commandStatus"] = command.CommandStatus,
                    ["ageSeconds"] = (int)Math.Max(0, age.TotalSeconds),
                }, targetType: "DeviceCommand", targetId: command.Id, now: now);
            queued++;
        }

        // Close the alerts of commands that finished (or vanished). An unconfirmed outcome stays open:
        // nothing will ever confirm it, and one alert is already out.
        var openCommandIds = open.Values.Where(a => a.CommandId.HasValue).Select(a => a.CommandId!.Value).ToList();
        if (openCommandIds.Count > 0)
        {
            var current = (await db.DeviceCommands.AsNoTracking().Where(c => openCommandIds.Contains(c.Id))
                .Select(c => new { c.Id, c.CommandStatus, c.CompletedAt, c.CompletionSessionId }).ToListAsync(ct)).ToDictionary(c => c.Id);
            foreach (var (key, alert) in open)
            {
                if (alert.CommandId is not { } commandId) continue;
                current.TryGetValue(commandId, out var found);
                var status = found?.CommandStatus;
                var stillStuck = status != null && (LiveCommandStatuses.Contains(status) ||
                    (status == "UNKNOWN" && found!.CompletionSessionId == null && found.CompletedAt >= unknownSince));
                if (stillStuck) { state.Forget(key + ":clear"); continue; }
                if (!ClearedLongEnough(state, key, now, options)) continue;
                Resolve(db, OperationalAlertTypes.CommandStuck, key, alert, now,
                    status == null ? "The command no longer exists."
                        : status == "UNKNOWN" && found!.CompletionSessionId != null ? "The lock command ran out of retries; it is now reported as a lock recovery failure."
                        : status == "UNKNOWN" ? "Nothing confirmed the command's outcome; the alert was closed after 24 hours."
                        : $"The command finished as {status}.",
                    new Dictionary<string, object?> { ["commandId"] = commandId, ["commandStatus"] = status });
                state.Forget(key + ":clear");
                queued++;
            }
        }
        return queued;
    }

    private static string? StuckReason(DeviceCommand command, DateTime now, OperationalAlertOptions options)
    {
        switch (command.CommandStatus)
        {
            case "PENDING" when now - command.RequestedAt >= options.PendingCommandAfter:
                return $"has not been delivered for {Minutes(now - command.RequestedAt)} (the PC is offline or not connected)";
            case "DISPATCHED" when now - (command.DispatchedAt ?? command.RequestedAt) >= options.DispatchedCommandAfter:
                return $"was sent {Minutes(now - (command.DispatchedAt ?? command.RequestedAt))} ago but the PC has not acknowledged it";
            case "ACKNOWLEDGED" when now - (command.DispatchedAt ?? command.RequestedAt) >= options.AcknowledgedCommandAfter:
                return $"was acknowledged {Minutes(now - (command.DispatchedAt ?? command.RequestedAt))} ago but has not completed";
            case "UNKNOWN":
                return "ran out of time and its outcome was never confirmed";
            default:
                return null;
        }
    }

    // ---- kiosk and agent -------------------------------------------------------------------------------

    private static async Task<int> EvaluateDevicesAsync(
        GamingCafeDbContext db, OperationalAlertState state, OperationalAlertOptions options, DateTime now, CancellationToken ct)
    {
        var queued = 0;
        var since = now - options.Lookback;
        var mismatchOpen = await OpenAlertsAsync(db, OperationalAlertTypes.KioskStateMismatch, since, ct);
        var companionOpen = await OpenAlertsAsync(db, OperationalAlertTypes.KioskCompanionUnresponsive, since, ct);
        var recoveryOpen = await OpenAlertsAsync(db, OperationalAlertTypes.KioskRecoveryFailed, since, ct);
        var staleOpen = await OpenAlertsAsync(db, OperationalAlertTypes.AgentStale, since, ct);

        var timeout = await db.SystemSettings.AsNoTracking()
            .Where(s => s.SettingKey == DeviceConnectivity.SettingKey).Select(s => s.SettingValue).FirstOrDefaultAsync(ct);
        var cutoff = DeviceConnectivity.Cutoff(now, timeout);

        var devices = await db.Devices.AsNoTracking().Include(d => d.Status)
            .Where(d => d.RegistrationStatus == RegistrationStatuses.Approved).ToListAsync(ct);
        var withLiveSession = (await db.GamingSessions.AsNoTracking()
            .Where(s => s.SessionStatus == SessionStatuses.Active || s.SessionStatus == SessionStatuses.Paused)
            .Select(s => s.DeviceId).Distinct().ToListAsync(ct)).ToHashSet();
        // The newest session-completion lock command of each PC, however old: a lock that ran out of retries
        // stays a problem until a later lock (or an unlock) replaces it.
        var newestLocks = await db.DeviceCommands.AsNoTracking()
            .Where(c => c.CompletionSessionId != null &&
                        c.RequestedAt == db.DeviceCommands
                            .Where(other => other.DeviceId == c.DeviceId && other.CompletionSessionId != null)
                            .Max(other => other.RequestedAt))
            .ToListAsync(ct);
        var latestLock = new Dictionary<Guid, DeviceCommand>();
        foreach (var command in newestLocks) latestLock.TryAdd(command.DeviceId, command);

        foreach (var device in devices)
        {
            var online = DeviceConnectivity.IsOnline(device, cutoff);
            var maintenance = DeviceState.IsInMaintenance(device, now);
            latestLock.TryGetValue(device.Id, out var lastLock);
            var lockState = DeviceState.ComputeLockVisibilityState(device, online, maintenance, lastLock, cutoff);
            var observed = device.ObservedKioskState;
            var lastSeen = device.Status?.LastSeenAt;
            var hasSession = withLiveSession.Contains(device.Id);

            // A PC in maintenance is expected to be unlocked, unlocked-looking or silent, so none of this applies.
            // ERROR is reported as "lock screen not responding" instead, so one fault is one alert.
            var mismatch = !maintenance && lockState == "STATE_MISMATCH" && observed != "ERROR";
            var companion = !maintenance && online && observed is "UNKNOWN" or "ERROR";
            var recoveryExhausted = !maintenance && lockState == "RETRY_EXHAUSTED";
            var recoveryFailing = !maintenance && lockState == "LOCK_FAILED";
            var stale = !maintenance && lastSeen != null && lastSeen <= now - options.AgentStaleAfter &&
                        (hasSession || device.Status?.ReportedPowerState == "ON");

            queued += Handle(db, state, options, now, mismatchOpen, device, OperationalAlertTypes.KioskStateMismatch,
                $"kiosk-mismatch:{device.Id}", mismatch, options.KioskMismatchAfter,
                () => ($"Kiosk state mismatch on {device.DeviceCode}",
                    $"{Name(device)} should be {device.DesiredKioskState} but its lock screen reports {observed}.",
                    Kiosk(device, lockState)),
                maintenance ? "The PC is in maintenance." : $"The lock screen reports {observed}; the lock state is now {lockState}.");

            queued += Handle(db, state, options, now, companionOpen, device, OperationalAlertTypes.KioskCompanionUnresponsive,
                $"kiosk-companion:{device.Id}", companion, options.CompanionUnresponsiveAfter,
                () => ($"Lock screen not responding on {device.DeviceCode}",
                    $"The Agent on {Name(device)} is online but its lock screen is not reporting its state ({observed}).",
                    Kiosk(device, lockState)),
                maintenance ? "The PC is in maintenance." : online ? $"The lock screen reports {observed} again." : "The PC went offline, so it is reported as an offline PC instead.");

            queued += Handle(db, state, options, now, recoveryOpen, device, OperationalAlertTypes.KioskRecoveryFailed,
                $"kiosk-recovery:{device.Id}", recoveryExhausted || recoveryFailing,
                recoveryExhausted ? TimeSpan.Zero : options.RecoveryFailedAfter,
                () => ($"Lock recovery failed on {device.DeviceCode}",
                    recoveryExhausted
                        ? $"The lock command for {Name(device)} was retried the maximum number of times without success. The PC may be unlocked."
                        : $"The lock command for {Name(device)} keeps failing. The PC may be unlocked.",
                    Kiosk(device, lockState)),
                maintenance ? "The PC is in maintenance." : $"The lock command no longer fails; the lock state is now {lockState}.");

            queued += Handle(db, state, options, now, staleOpen, device, OperationalAlertTypes.AgentStale,
                $"agent-stale:{device.Id}", stale, TimeSpan.Zero,
                () => ($"Agent not reporting on {device.DeviceCode}",
                    $"{Name(device)} has not reported for {Minutes(now - lastSeen!.Value)} while it {(hasSession ? "has a live session" : "was last reported ON")}.",
                    new Dictionary<string, object?> { ["lastSeenAtUtc"] = lastSeen, ["hasLiveSession"] = hasSession }),
                maintenance ? "The PC is in maintenance." : "The Agent is reporting again or the PC no longer needs to report.");
        }

        // A PC that was revoked or removed can no longer clear its own alerts.
        var inService = devices.Select(d => d.Id).ToHashSet();
        foreach (var (kind, open) in new[]
        {
            (OperationalAlertTypes.KioskStateMismatch, mismatchOpen), (OperationalAlertTypes.KioskCompanionUnresponsive, companionOpen),
            (OperationalAlertTypes.KioskRecoveryFailed, recoveryOpen), (OperationalAlertTypes.AgentStale, staleOpen),
        })
            foreach (var (key, alert) in open)
            {
                if (alert.DeviceId is not { } id || inService.Contains(id)) continue;
                Resolve(db, kind, key, alert, now, "The PC is no longer in service.", null);
                state.Forget(key); state.Forget(key + ":clear");
                queued++;
            }
        return queued;
    }

    /// <summary>Raises, keeps or closes one alert for one PC and returns how many events were queued (0 or 1).</summary>
    private static int Handle(
        GamingCafeDbContext db, OperationalAlertState state, OperationalAlertOptions options, DateTime now,
        Dictionary<string, OpenAlert> open, Device device, string kind, string key, bool condition, TimeSpan after,
        Func<(string Title, string Message, Dictionary<string, object?> Extra)> describe, string clearedReason)
    {
        if (condition)
        {
            state.Forget(key + ":clear");
            var since = state.FirstSeen(key, now);
            if (open.ContainsKey(key) || now - since < after) return 0;
            var (title, message, extra) = describe();
            extra["conditionSinceUtc"] = since;
            Raise(db, kind, key, device, title, message, extra, "Device", device.Id, now);
            open[key] = new OpenAlert(key, device.Id, null, device.BranchId);
            return 1;
        }

        state.Forget(key);
        if (!open.TryGetValue(key, out var alert)) { state.Forget(key + ":clear"); return 0; }
        if (!ClearedLongEnough(state, key, now, options)) return 0;
        Resolve(db, kind, key, alert, now, clearedReason, new Dictionary<string, object?> { ["deviceCode"] = device.DeviceCode });
        open.Remove(key);
        state.Forget(key + ":clear");
        return 1;
    }

    private static Dictionary<string, object?> Kiosk(Device device, string lockState) => new()
    {
        ["desiredKioskState"] = device.DesiredKioskState,
        ["observedKioskState"] = device.ObservedKioskState,
        ["lockState"] = lockState,
        ["kioskObservedAtUtc"] = device.KioskStateUpdatedAtUtc,
    };

    private static bool ClearedLongEnough(OperationalAlertState state, string key, DateTime now, OperationalAlertOptions options) =>
        now - state.FirstSeen(key + ":clear", now) >= options.ResolveAfter;

    // ---- raising, resolving and reading open alerts ------------------------------------------------------

    private sealed record OpenAlert(string Key, Guid? DeviceId, Guid? CommandId, Guid BranchId);

    /// <summary>
    /// The alerts whose latest event is "raised". Read from the outbox itself, so it survives a restart and
    /// there is exactly one open alert per key however often the checks run.
    /// </summary>
    private static async Task<Dictionary<string, OpenAlert>> OpenAlertsAsync(
        GamingCafeDbContext db, string kind, DateTime since, CancellationToken ct)
    {
        var resolvedType = OperationalAlertTypes.Resolved(kind);
        var events = await db.NotificationOutbox.AsNoTracking()
            .Where(o => o.CreatedAtUtc >= since && (o.EventType == kind || o.EventType == resolvedType))
            .OrderBy(o => o.CreatedAtUtc).ThenBy(o => o.Id)
            .Select(o => new { o.EventType, o.PayloadJson }).ToListAsync(ct);

        var open = new Dictionary<string, OpenAlert>(StringComparer.Ordinal);
        foreach (var item in events)
        {
            string? key = null; Guid? deviceId = null, commandId = null; Guid branchId = Guid.Empty;
            try
            {
                using var doc = JsonDocument.Parse(item.PayloadJson);
                var root = doc.RootElement;
                key = root.TryGetProperty("alertKey", out var k) ? k.GetString() : null;
                deviceId = ReadGuid(root, "deviceId");
                commandId = ReadGuid(root, "commandId");
                branchId = ReadGuid(root, "branchId") ?? Guid.Empty;
            }
            catch (JsonException) { }
            if (key == null) continue;
            if (item.EventType == kind) open[key] = new OpenAlert(key, deviceId, commandId, branchId);
            else open.Remove(key);
        }
        return open;
    }

    private static Guid? ReadGuid(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out var id) ? id : null;

    private static void Raise(
        GamingCafeDbContext db, string kind, string key, Device device, string title, string message,
        Dictionary<string, object?> extra, string targetType, Guid targetId, DateTime now)
    {
        var payload = new Dictionary<string, object?>(extra)
        {
            ["alertKey"] = key, ["kind"] = kind, ["state"] = "RAISED",
            ["deviceId"] = device.Id, ["deviceCode"] = device.DeviceCode, ["branchId"] = device.BranchId,
            ["title"] = title, ["message"] = message, ["raisedAtUtc"] = now,
        };
        DeviceNotifications.EnqueueScoped(db, kind, device.BranchId, OperationalAlertTypes.HubMethod, payload);
        Audit(db, "ALERT_RAISED", targetType, targetId, new { kind, alertKey = key, deviceId = device.Id, message }, now);
    }

    private static void Resolve(
        GamingCafeDbContext db, string kind, string key, OpenAlert alert, DateTime now, string reason, Dictionary<string, object?>? extra)
    {
        // The branch comes from the raised event, so the closing notice goes to the same people even if the PC is gone.
        if (alert.BranchId == Guid.Empty) return;
        var payload = new Dictionary<string, object?>(extra ?? [])
        {
            ["alertKey"] = key, ["kind"] = kind, ["state"] = "RESOLVED",
            ["deviceId"] = alert.DeviceId, ["branchId"] = alert.BranchId, ["reason"] = reason,
            ["title"] = "Resolved: " + KindLabel(kind), ["message"] = reason, ["resolvedAtUtc"] = now,
        };
        if (alert.CommandId != null) payload["commandId"] = alert.CommandId;
        DeviceNotifications.EnqueueScoped(db, OperationalAlertTypes.Resolved(kind), alert.BranchId, OperationalAlertTypes.HubMethod, payload);
        var (targetType, targetId) = alert.CommandId is { } cid ? ("DeviceCommand", cid) : ("Device", alert.DeviceId ?? Guid.Empty);
        Audit(db, "ALERT_RESOLVED", targetType, targetId, new { kind, alertKey = key, reason }, now);
    }

    private static void Audit(GamingCafeDbContext db, string action, string targetType, Guid targetId, object details, DateTime now) =>
        db.AuditLogs.Add(new AuditLog
        {
            // Raised by the server itself, not by a person.
            UserId = null, Action = action, TargetType = targetType, TargetId = targetId == Guid.Empty ? null : targetId,
            Details = JsonSerializer.Serialize(details), OccurredAt = now,
        });

    private static string KindLabel(string kind) => kind switch
    {
        OperationalAlertTypes.CommandStuck => "stuck command",
        OperationalAlertTypes.KioskStateMismatch => "kiosk state mismatch",
        OperationalAlertTypes.KioskCompanionUnresponsive => "lock screen not responding",
        OperationalAlertTypes.KioskRecoveryFailed => "lock recovery failed",
        OperationalAlertTypes.AgentStale => "agent not reporting",
        _ => kind,
    };

    private static string Name(Device device) =>
        string.IsNullOrWhiteSpace(device.DisplayName) ? device.DeviceCode : device.DisplayName;

    private static string Minutes(TimeSpan span) =>
        span.TotalMinutes < 1 ? $"{(int)Math.Max(1, span.TotalSeconds)} seconds" : $"{(int)span.TotalMinutes} minute(s)";
}
