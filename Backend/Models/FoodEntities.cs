namespace GamingCafe.Api.Models;

/// <summary>The processed (re-encoded) photo of a product, shown on the gaming PCs' food menu.</summary>
public class FoodProductImage
{
    public Guid ProductId { get; set; }
    public PosProduct? Product { get; set; }
    public byte[] Image { get; set; } = [];
    public byte[] Thumbnail { get; set; } = [];
    public int Width { get; set; }
    public int Height { get; set; }
    /// <summary>Changes with every replacement so stations know to fetch the new picture.</summary>
    public Guid Version { get; set; } = Guid.NewGuid();
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public Guid? UpdatedByUserId { get; set; }
    public User? UpdatedByUser { get; set; }
}

/// <summary>
/// A food order placed from a gaming PC: the kitchen workflow of a wallet-paid POS order (NEW → PREPARING → READY → DELIVERED,
/// or CANCELLED with the money and stock returned).
/// </summary>
public class FoodOrder
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PosOrderId { get; set; }
    public PosOrder? PosOrder { get; set; }
    public Guid SessionId { get; set; }
    public GamingSession? Session { get; set; }
    public Guid DeviceId { get; set; }
    public Device? Device { get; set; }
    public Guid CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public string IdempotencyKey { get; set; } = string.Empty;
    public string Status { get; set; } = FoodOrderStatuses.New;
    public string? Note { get; set; }
    public Guid WalletTransactionId { get; set; }
    public WalletTransaction? WalletTransaction { get; set; }
    public Guid? RefundWalletTransactionId { get; set; }
    public WalletTransaction? RefundWalletTransaction { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public Guid? UpdatedByUserId { get; set; }
    public User? UpdatedByUser { get; set; }
}

public static class FoodOrderStatuses
{
    public const string New = "NEW";
    public const string Preparing = "PREPARING";
    public const string Ready = "READY";
    public const string Delivered = "DELIVERED";
    public const string Cancelled = "CANCELLED";

    /// <summary>Kitchen steps only move forward; a delivered or cancelled order is closed.</summary>
    public static bool CanMove(string from, string to) => (from, to) switch
    {
        (New, Preparing or Ready or Delivered) => true,
        (Preparing, Ready or Delivered) => true,
        (Ready, Delivered) => true,
        _ => false,
    };
}
