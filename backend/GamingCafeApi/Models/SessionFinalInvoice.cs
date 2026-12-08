namespace GamingCafe.Api.Models;

/// <summary>
/// The single finalized invoice of a completed gaming session (M02). It is composed once, from the
/// session's issued invoices and their pricing and tax snapshots, and is immutable afterwards:
/// the database rejects UPDATE and DELETE on it and on its lines, and the DbContext refuses to save
/// a modified or deleted instance.
/// </summary>
public sealed class SessionFinalInvoice
{
    public const string SourceSessionCompletion = "SESSION_COMPLETION";
    public const string SourceApi = "API";
    /// <summary>Header tax method when the lines use different methods (INCLUSIVE and EXCLUSIVE).</summary>
    public const string TaxMethodMixed = "MIXED";

    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid SessionId { get; init; }
    public Guid FinalizationId { get; init; }
    /// <summary>FIN-{completion date}-{first 12 hex digits of the session id}; unique in the database.</summary>
    public string FinalInvoiceNumber { get; init; } = null!;
    public string Currency { get; init; } = null!;
    public string BillingPolicy { get; init; } = null!;
    /// <summary>INCLUSIVE or EXCLUSIVE when every line uses it, otherwise MIXED.</summary>
    public string TaxMethod { get; init; } = null!;
    public decimal Subtotal { get; init; }
    public decimal DiscountAmount { get; init; }
    public decimal TaxAmount { get; init; }
    public decimal TotalAmount { get; init; }
    public int LineCount { get; init; }
    public DateTime SessionCompletedAtUtc { get; init; }
    public DateTime FinalizedAtUtc { get; init; }
    public Guid? FinalizedByUserId { get; init; }
    public string FinalizationSource { get; init; } = null!;

    public List<SessionFinalInvoiceLine> Lines { get; init; } = [];
}

/// <summary>An immutable line of a <see cref="SessionFinalInvoice"/>; one per billable issued invoice.</summary>
public sealed class SessionFinalInvoiceLine
{
    public const string TypeSession = "SESSION";
    public const string TypeExtension = "EXTENSION";

    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid FinalInvoiceId { get; init; }
    public int LineNumber { get; init; }
    public Guid SourceInvoiceId { get; init; }
    public string SourceInvoiceNumber { get; init; } = null!;
    public string LineType { get; init; } = null!;
    public string Description { get; init; } = null!;
    public decimal Quantity { get; init; }
    public decimal UnitPrice { get; init; }
    public decimal LineSubtotal { get; init; }
    public decimal DiscountAmount { get; init; }
    public decimal LineTotal { get; init; }
    /// <summary>The source invoice's tax method snapshot (INCLUSIVE or EXCLUSIVE).</summary>
    public string TaxMethod { get; init; } = null!;
    public decimal TaxPercentage { get; init; }
    public decimal TaxAmount { get; init; }
}
