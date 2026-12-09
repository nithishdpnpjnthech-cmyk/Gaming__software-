namespace GamingCafe.Api.Models;

/// <summary>Ledger vocabulary for session_payments (M02 payment recording).</summary>
public static class PaymentLedgerTypes
{
    public const string InitialPayment = "INITIAL_PAYMENT";
    public const string ExtensionPayment = "EXTENSION_PAYMENT";
    public const string Adjustment = "ADJUSTMENT";
    public const string Refund = "REFUND";
    public const string Void = "VOID";

    public const string Cash = "CASH";
    public const string Upi = "UPI";
    public const string Card = "CARD";
    public const string Wallet = "WALLET";

    /// <summary>Methods staff may record by hand. WALLET needs the prepaid-wallet module (M01), which is not available.</summary>
    public static readonly IReadOnlySet<string> RecordableMethods = new HashSet<string>(StringComparer.Ordinal) { Cash, Upi, Card };

    /// <summary>UPI and card payments are recorded only with the terminal or app transaction reference.</summary>
    public static bool RequiresReference(string method) => method is Upi or Card;
}

/// <summary>One immutable receipt per money-moving ledger row (payment, refund, void or adjustment).</summary>
public sealed class PaymentReceipt
{
    public const string TypePayment = "PAYMENT";
    public const string TypeRefund = "REFUND";
    public const string TypeVoid = "VOID";
    public const string TypeAdjustment = "ADJUSTMENT";

    public Guid Id { get; set; } = Guid.NewGuid();
    public string ReceiptNumber { get; set; } = string.Empty;
    public Guid PaymentId { get; set; }
    public SessionPayment? Payment { get; set; }
    public Guid InvoiceId { get; set; }
    public SessionInvoice? Invoice { get; set; }
    public string ReceiptType { get; set; } = TypePayment;
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "INR";
    public string PaymentMethod { get; set; } = string.Empty;
    public string? PaymentReference { get; set; }
    public DateTime PaidAtUtc { get; set; }
    public Guid? IssuedByUserId { get; set; }
    public User? IssuedByUser { get; set; }
    public decimal InvoiceTotal { get; set; }
    public decimal AmountSettledAfter { get; set; }
    public decimal AmountRefundedAfter { get; set; }
    public decimal OutstandingAfter { get; set; }
    public DateTime IssuedAtUtc { get; set; }
}

/// <summary>A recorded day-end reconciliation of invoices, payments, receipts and the cash drawer.</summary>
public sealed class PaymentReconciliation
{
    public const string StatusBalanced = "BALANCED";
    public const string StatusDiscrepancy = "DISCREPANCY";

    public Guid Id { get; set; } = Guid.NewGuid();
    public DateOnly BusinessDate { get; set; }
    public string TimeZone { get; set; } = string.Empty;
    public DateTime WindowStartUtc { get; set; }
    public DateTime WindowEndUtc { get; set; }

    public int InvoiceCount { get; set; }
    public decimal InvoiceTotal { get; set; }
    public decimal InvoiceSettledTotal { get; set; }
    public decimal InvoiceOutstandingTotal { get; set; }

    public int PaymentCount { get; set; }
    public decimal PaymentsTotal { get; set; }
    public decimal RefundsTotal { get; set; }
    public decimal VoidsTotal { get; set; }
    public decimal AdjustmentsTotal { get; set; }
    public decimal NetCollected { get; set; }

    public int ReceiptCount { get; set; }
    public decimal ReceiptsTotal { get; set; }
    public int PaymentsWithoutReceipt { get; set; }

    public decimal CashNet { get; set; }
    public decimal UpiNet { get; set; }
    public decimal CardNet { get; set; }
    public decimal OtherNet { get; set; }

    public int ShiftCount { get; set; }
    public decimal OpeningCash { get; set; }
    public decimal CashAdditions { get; set; }
    public decimal CashWithdrawals { get; set; }
    public decimal ExpectedClosingCash { get; set; }
    public decimal CountedCash { get; set; }
    public decimal CashDifference { get; set; }

    public string Status { get; set; } = StatusBalanced;
    public string? Notes { get; set; }
    public Guid ReconciledByUserId { get; set; }
    public User? ReconciledByUser { get; set; }
    public DateTime ReconciledAtUtc { get; set; }
}
