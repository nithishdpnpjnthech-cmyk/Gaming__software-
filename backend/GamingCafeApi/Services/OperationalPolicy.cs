namespace GamingCafe.Api.Services;

public sealed class OperationalPolicy
{
    public OperationalPolicy(IConfiguration configuration)
    {
        KioskGraceSeconds = Read("KioskMismatchGraceSeconds", 30, 1, 3600);
        ProbeIntervalSeconds = Read("ProbeIntervalSeconds", 5, 1, 60);
        MaxDeliveryAttempts = Read("MaxDeliveryAttempts", 5, 1, 20);
        RetryBaseSeconds = Read("RetryBaseSeconds", 5, 1, 300);
        RetryMaxSeconds = Read("RetryMaxSeconds", 300, RetryBaseSeconds, 3600);
        SendTimeoutSeconds = Read("SendTimeoutSeconds", 15, 1, 120);
        // Validate proposed retention windows without enabling any deletion.
        Read("Retention:DeliveredDays", 30, 1, 3650);
        Read("Retention:ReadInboxDays", 90, 1, 3650);
        Read("Retention:ResolvedIncidentDays", 180, 1, 3650);

        int Read(string key, int fallback, int minimum, int maximum)
        {
            var value = configuration.GetValue($"Operational:{key}", fallback);
            if (value < minimum || value > maximum)
                throw new InvalidOperationException($"Operational:{key} must be between {minimum} and {maximum}.");
            return value;
        }
    }

    public int KioskGraceSeconds { get; }
    public int ProbeIntervalSeconds { get; }
    public int MaxDeliveryAttempts { get; }
    public int RetryBaseSeconds { get; }
    public int RetryMaxSeconds { get; }
    public int SendTimeoutSeconds { get; }
}
