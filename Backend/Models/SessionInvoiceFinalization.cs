namespace GamingCafe.Api.Models;

internal sealed class SessionInvoiceFinalization
{
    internal const string PurchasedDurationPolicy = "purchased-duration-v1";

    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid SessionId { get; init; }
    public long SessionEventId { get; init; }
    public string TerminalStatus { get; init; } = null!;
    public string Reason { get; init; } = null!;
    public DateTime CompletedAtUtc { get; init; }
    public DateTime FinalizedAtUtc { get; init; }
    public string BillingPolicy { get; init; } = PurchasedDurationPolicy;
    public Guid[] InvoiceIds { get; init; } = [];
    public Guid? ActorUserId { get; init; }
    public Guid CorrelationId { get; init; }
}
