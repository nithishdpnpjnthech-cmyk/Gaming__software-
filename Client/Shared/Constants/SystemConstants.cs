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

    public static readonly string[] AllowedCommands = [
        Wake, Shutdown, Restart, Sleep, Hibernate, Lock, Unlock, GetStatus,
        StartSession, PauseSession, ResumeSession, EndSession, UpdateSessionTimer, LaunchGame,
        PlayerMessage, EnterMaintenance, ExitMaintenance, RefreshConfiguration, CloseApprovedApplication, UpdateClient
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
