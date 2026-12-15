namespace GamingCafe.Shared.Constants;

public static class CommandTypes
{
    public const string Wake = "WAKE";
    public const string Shutdown = "SHUTDOWN";
    public const string Restart = "RESTART";
    public const string Sleep = "SLEEP";
    public const string Hibernate = "HIBERNATE";
    public const string Lock = "LOCK";
    public const string Unlock = "UNLOCK";
    public const string GetStatus = "GET_STATUS";
    public const string StartSession = "START_SESSION";
    public const string PauseSession = "PAUSE_SESSION";
    public const string ResumeSession = "RESUME_SESSION";
    public const string EndSession = "END_SESSION";
    public const string UpdateSessionTimer = "UPDATE_SESSION_TIMER";
    public const string LaunchGame = "LAUNCH_GAME";
    public const string PlayerMessage = "PLAYER_MESSAGE";
    public const string EnterMaintenance = "ENTER_MAINTENANCE";
    public const string ExitMaintenance = "EXIT_MAINTENANCE";
    public const string RefreshConfiguration = "REFRESH_CONFIGURATION";
    public const string CloseApprovedApplication = "CLOSE_APPROVED_APPLICATION";
    public const string UpdateClient = "UPDATE_CLIENT";

    public const string WakeOnLan = "WAKE_ON_LAN";

    public static string Normalize(string? commandType)
    {
        var normalized = (commandType ?? string.Empty).Trim().ToUpperInvariant();
        return normalized == WakeOnLan ? Wake : normalized;
    }

    /// <summary>
    /// Commands an administrator may dispatch to a PC, each with an Agent execution handler. Session lifecycle is not a
    /// device command: sessions are started, paused, resumed, extended and ended through the Sessions API, which bills
    /// them and from which the Agent reconciles the authoritative session snapshot. The session names below were once
    /// accepted here, created as commands and always failed on the Agent ("not supported").
    /// </summary>
    public static readonly string[] AllowedCommands = [
        Wake, Shutdown, Restart, Sleep, Hibernate, Lock, Unlock, GetStatus, LaunchGame,
        PlayerMessage, EnterMaintenance, ExitMaintenance, RefreshConfiguration, CloseApprovedApplication, UpdateClient
    ];

    /// <summary>Session lifecycle names that are rejected as device commands (use the Sessions API).</summary>
    public static readonly string[] SessionLifecycleNames = [StartSession, PauseSession, ResumeSession, EndSession, UpdateSessionTimer];
}

/// <summary>The stages of a remote Client update, in order. The Agent reports each; the dashboard shows the latest.</summary>
public static class UpdatePhases
{
    public const string Requested = "REQUESTED";
    public const string EligibilityVerified = "ELIGIBILITY_VERIFIED";
    public const string Downloading = "DOWNLOADING";
    public const string DownloadCompleted = "DOWNLOAD_COMPLETED";
    public const string PackageVerified = "PACKAGE_VERIFIED";
    public const string InstallStarted = "INSTALL_STARTED";
    public const string AgentReconnected = "AGENT_RECONNECTED";
    public const string VersionVerified = "VERSION_VERIFIED";
    public const string ServiceHealthVerified = "SERVICE_HEALTH_VERIFIED";
    public const string LockScreenVerified = "LOCKSCREEN_VERIFIED";
    public const string Completed = "COMPLETED";
    public const string Failed = "FAILED";

    public static readonly string[] All =
    [
        Requested, EligibilityVerified, Downloading, DownloadCompleted, PackageVerified, InstallStarted,
        AgentReconnected, VersionVerified, ServiceHealthVerified, LockScreenVerified, Completed, Failed
    ];
}

public static class SessionStatuses
{
    public const string Created = "CREATED";
    public const string Active = "ACTIVE";
    public const string Paused = "PAUSED";
    public const string Completed = "COMPLETED";
    public const string Cancelled = "CANCELLED";
    public const string Terminated = "TERMINATED";
}

public static class PricingTypes
{
    public const string Hourly = "HOURLY";
    public const string Package = "PACKAGE";
    public const string Custom = "CUSTOM";
}

public static class PaymentStatuses
{
    public const string Pending = "PENDING";
    public const string Paid = "PAID";
    public const string Refunded = "REFUNDED";
    public const string Failed = "FAILED";
}

public static class ExtensionRequestStatuses
{
    public const string Pending = "PENDING";
    public const string Approved = "APPROVED";
    public const string Rejected = "REJECTED";
    public const string Expired = "EXPIRED";
    public const string Cancelled = "CANCELLED";
}

public static class RegistrationStatuses
{
    public const string Pending = "PENDING";
    public const string Approved = "APPROVED";
    public const string Rejected = "REJECTED";
    public const string Revoked = "REVOKED";
}

public static class CredentialStatuses
{
    public const string Pending = "PENDING";
    public const string Active = "ACTIVE";
    public const string Revoked = "REVOKED";
    public const string Expired = "EXPIRED";
}

public static class PowerStates
{
    public const string On = "ON";
    public const string Sleep = "SLEEP";
    public const string Hibernate = "HIBERNATE";
    public const string Shutdown = "SHUTDOWN";
    public const string Unknown = "UNKNOWN";
}
