namespace GamingCafe.Api.Models;

public class MembershipPlan
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BranchId { get; set; } = BranchDefaults.DefaultBranchId;
    public Branch? Branch { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public decimal MonthlyPrice { get; set; }
    public decimal DiscountPercent { get; set; }
    public int IncludedMinutes { get; set; }
    public bool RolloverEnabled { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class CustomerMembership
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BranchId { get; set; } = BranchDefaults.DefaultBranchId;
    public Branch? Branch { get; set; }
    public Guid CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public Guid PlanId { get; set; }
    public MembershipPlan? Plan { get; set; }
    public string Status { get; set; } = "ACTIVE"; // ACTIVE, EXPIRED, CANCELLED
    public DateTime StartsAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAtUtc { get; set; }
    public int RemainingIncludedMinutes { get; set; }
    public Guid? AssignedByUserId { get; set; }
    public User? AssignedByUser { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class WalletAccount
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BranchId { get; set; } = BranchDefaults.DefaultBranchId;
    public Branch? Branch { get; set; }
    public Guid CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public decimal Balance { get; set; }
    public string Currency { get; set; } = "INR";
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public ICollection<WalletTransaction> Transactions { get; set; } = new List<WalletTransaction>();
}

public class WalletTransaction
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BranchId { get; set; } = BranchDefaults.DefaultBranchId;
    public Guid WalletId { get; set; }
    public WalletAccount? Wallet { get; set; }
    public Guid CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public string TransactionType { get; set; } = "TOPUP"; // TOPUP, DEBIT, REFUND, ADJUSTMENT
    public decimal Amount { get; set; } // Positive for TOPUP/REFUND, negative for DEBIT
    public decimal BalanceAfter { get; set; }
    public string PaymentMethod { get; set; } = "CASH";
    public string? ReferenceType { get; set; }
    public Guid? ReferenceId { get; set; }
    public string IdempotencyKey { get; set; } = Guid.NewGuid().ToString();
    public string? Notes { get; set; }
    public Guid? RecordedByUserId { get; set; }
    public User? RecordedByUser { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
