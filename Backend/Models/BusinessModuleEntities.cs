namespace GamingCafe.Api.Models;

public class CashDrawerShift
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BranchId { get; set; } = BranchDefaults.DefaultBranchId;
    public Guid OpenedByUserId { get; set; }
    public User? OpenedByUser { get; set; }
    public Guid? ClosedByUserId { get; set; }
    public User? ClosedByUser { get; set; }
    public decimal OpeningBalance { get; set; }
    public decimal ExpectedClosingCash { get; set; }
    public decimal? ActualClosingCash { get; set; }
    public decimal? Discrepancy { get; set; }
    public string Status { get; set; } = "OPEN"; // OPEN, CLOSED
    public string? Notes { get; set; }
    public DateTime OpenedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ClosedAtUtc { get; set; }
    public ICollection<CashDrawerMovement> Movements { get; set; } = new List<CashDrawerMovement>();
}

public class CashDrawerMovement
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ShiftId { get; set; }
    public CashDrawerShift? Shift { get; set; }
    public string MovementType { get; set; } = string.Empty; // ADDITION, WITHDRAWAL, PAYMENT
    public decimal Amount { get; set; }
    public string Reason { get; set; } = string.Empty;
    public Guid RecordedByUserId { get; set; }
    public User? RecordedByUser { get; set; }
    public DateTime OccurredAtUtc { get; set; } = DateTime.UtcNow;
}

public class ExpenseCategory
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class Expense
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BranchId { get; set; } = BranchDefaults.DefaultBranchId;
    public Guid CategoryId { get; set; }
    public ExpenseCategory? Category { get; set; }
    public decimal Amount { get; set; }
    public string Description { get; set; } = string.Empty;
    public DateTime ExpenseDateUtc { get; set; } = DateTime.UtcNow;
    public Guid StaffUserId { get; set; }
    public User? StaffUser { get; set; }
    public string Status { get; set; } = "RECORDED"; // RECORDED, REVERSED
    public Guid? ReversedByUserId { get; set; }
    public User? ReversedByUser { get; set; }
    public string? ReversalReason { get; set; }
    public DateTime? ReversedAtUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class Offer
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string DiscountType { get; set; } = "PERCENTAGE"; // PERCENTAGE, FIXED
    public decimal DiscountValue { get; set; }
    public DateTime ValidFromUtc { get; set; }
    public DateTime ValidToUtc { get; set; }
    public bool IsActive { get; set; } = true;
    public Guid CreatedByUserId { get; set; }
    public User? CreatedByUser { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class OfferApplication
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OfferId { get; set; }
    public Offer? Offer { get; set; }
    public Guid InvoiceId { get; set; }
    public SessionInvoice? Invoice { get; set; }
    public decimal DiscountAmount { get; set; }
    public Guid AppliedByUserId { get; set; }
    public User? AppliedByUser { get; set; }
    public DateTime AppliedAtUtc { get; set; } = DateTime.UtcNow;
}

public class PosCategory
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class PosProduct
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BranchId { get; set; } = BranchDefaults.DefaultBranchId;
    public Guid CategoryId { get; set; }
    public PosCategory? Category { get; set; }
    public string Name { get; set; } = string.Empty;
    public decimal SellingPrice { get; set; }
    public int StockQuantity { get; set; }
    public bool IsAvailable { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class PosOrder
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BranchId { get; set; } = BranchDefaults.DefaultBranchId;
    public string OrderNumber { get; set; } = string.Empty;
    public Guid? CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public Guid? SessionId { get; set; }
    public GamingSession? Session { get; set; }
    public decimal TotalAmount { get; set; }
    public string PaymentMethod { get; set; } = "CASH";
    public string PaymentStatus { get; set; } = "PAID"; // PAID, CANCELLED
    public Guid CreatedByUserId { get; set; }
    public User? CreatedByUser { get; set; }
    public Guid? CancelledByUserId { get; set; }
    public User? CancelledByUser { get; set; }
    public string? CancellationReason { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? CancelledAtUtc { get; set; }
    public ICollection<PosOrderItem> Items { get; set; } = new List<PosOrderItem>();
}

public class PosOrderItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrderId { get; set; }
    public PosOrder? Order { get; set; }
    public Guid ProductId { get; set; }
    public PosProduct? Product { get; set; }
    public string ProductNameSnapshot { get; set; } = string.Empty;
    public decimal UnitPriceSnapshot { get; set; }
    public int Quantity { get; set; }
    public decimal LineTotal { get; set; }
}

public class PosStockMovement
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProductId { get; set; }
    public PosProduct? Product { get; set; }
    public string MovementType { get; set; } = string.Empty; // SALE, RESTOCK, ADJUSTMENT, REVERSAL
    public int QuantityDelta { get; set; }
    public Guid? ReferenceId { get; set; }
    public string Reason { get; set; } = string.Empty;
    public Guid RecordedByUserId { get; set; }
    public User? RecordedByUser { get; set; }
    public DateTime OccurredAtUtc { get; set; } = DateTime.UtcNow;
}

public class StationBooking
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BranchId { get; set; } = BranchDefaults.DefaultBranchId;
    public Guid CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public Guid DeviceId { get; set; }
    public Device? Device { get; set; }
    public DateTime StartTimeUtc { get; set; }
    public int DurationMinutes { get; set; }
    public DateTime EndTimeUtc { get; set; }
    public string Status { get; set; } = "PENDING"; // PENDING, CONFIRMED, CANCELLED, CONVERTED
    /// <summary>
    /// A PENDING booking holds the station only until this time (booking.pending_hold_minutes after creation). After it, the
    /// hold no longer blocks other bookings or sessions; confirming it re-checks availability. Null on bookings created before
    /// holds were bounded: those keep blocking until confirmed or cancelled (conservative).
    /// </summary>
    public DateTime? HoldExpiresAtUtc { get; set; }
    public Guid? ConvertedSessionId { get; set; }
    public GamingSession? ConvertedSession { get; set; }
    public string? Notes { get; set; }
    public Guid CreatedByUserId { get; set; }
    public User? CreatedByUser { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class Game
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string? Publisher { get; set; }
    // Restricted raster data URL (PNG/JPEG/WebP only). Keeping artwork with the
    // catalog makes it available to disconnected station-library refreshes.
    public string? ArtworkDataUri { get; set; }
    public bool IsAvailable { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public ICollection<GameDevice> SupportedDevices { get; set; } = new List<GameDevice>();
}

public class GameDevice
{
    public Guid GameId { get; set; }
    public Game? Game { get; set; }
    public Guid DeviceId { get; set; }
    public Device? Device { get; set; }
    // Paths are per station; a title can legitimately be installed in a
    // different directory on each gaming PC.
    public string? ExecutablePath { get; set; }
    public string? WorkingDirectory { get; set; }
    public string? LaunchArgumentsJson { get; set; }
}

public class Tournament
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public Guid GameId { get; set; }
    public Game? Game { get; set; }
    public DateTime ScheduledAtUtc { get; set; }
    public int MaxParticipants { get; set; }
    public string Status { get; set; } = "SCHEDULED"; // SCHEDULED, OPEN, IN_PROGRESS, COMPLETED, CANCELLED
    public Guid? WinnerParticipantId { get; set; }
    public string? ResultNotes { get; set; }
    public Guid CreatedByUserId { get; set; }
    public User? CreatedByUser { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public ICollection<TournamentParticipant> Participants { get; set; } = new List<TournamentParticipant>();
}

public class TournamentParticipant
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TournamentId { get; set; }
    public Tournament? Tournament { get; set; }
    public Guid? CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public string ParticipantName { get; set; } = string.Empty;
    public int? Placement { get; set; }
    public string? ScoreNotes { get; set; }
    public DateTime RegisteredAtUtc { get; set; } = DateTime.UtcNow;
}

public class SessionTransfer
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SessionId { get; set; }
    public GamingSession? Session { get; set; }
    public Guid FromDeviceId { get; set; }
    public Device? FromDevice { get; set; }
    public Guid ToDeviceId { get; set; }
    public Device? ToDevice { get; set; }
    public Guid TransferredByUserId { get; set; }
    public User? TransferredByUser { get; set; }
    public string? Reason { get; set; }
    public DateTime TransferredAtUtc { get; set; } = DateTime.UtcNow;
}

public class PlayerMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DeviceId { get; set; }
    public Device? Device { get; set; }
    public Guid? SessionId { get; set; }
    public GamingSession? Session { get; set; }
    public string MessageText { get; set; } = string.Empty;
    public string DeliveryStatus { get; set; } = "DELIVERED"; // DELIVERED, FAILED
    public string? FailureReason { get; set; }
    public Guid SentByUserId { get; set; }
    public User? SentByUser { get; set; }
    public DateTime SentAtUtc { get; set; } = DateTime.UtcNow;
}
