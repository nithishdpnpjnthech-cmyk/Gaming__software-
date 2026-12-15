using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;

namespace GamingCafe.LockScreen.ViewModels;

public sealed record BillLineCard(string Description, string Amount, string Status, bool IsDue);

/// <summary>"Wallet &amp; bill" in the Player Hub: the running session's charges, what is paid and the wallet balance.</summary>
public sealed class CustomerBillViewModel(ICustomerPortal portal, Func<DateTime, string>? formatLocalTime = null) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private readonly Func<DateTime, string> _time = formatLocalTime ?? (utc => utc.ToLocalTime().ToString("h:mm tt", CultureInfo.InvariantCulture));
    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public ObservableCollection<BillLineCard> Lines { get; } = new();
    private bool _busy; public bool Busy { get => _busy; private set => Set(ref _busy, value); }
    private string? _message; public string? Message { get => _message; private set => Set(ref _message, value); }
    private string _totalText = string.Empty; public string TotalText { get => _totalText; private set => Set(ref _totalText, value); }
    private string _paidText = string.Empty; public string PaidText { get => _paidText; private set => Set(ref _paidText, value); }
    private string _dueText = string.Empty; public string DueText { get => _dueText; private set => Set(ref _dueText, value); }
    private bool _hasDue; public bool HasDue { get => _hasDue; private set => Set(ref _hasDue, value); }
    private string _walletText = string.Empty; public string WalletText { get => _walletText; private set => Set(ref _walletText, value); }
    private string _sessionText = string.Empty; public string SessionText { get => _sessionText; private set => Set(ref _sessionText, value); }
    private bool _available; public bool Available { get => _available; private set => Set(ref _available, value); }

    public async Task LoadAsync()
    {
        if (Busy) return;
        Busy = true;
        try
        {
            var reply = await portal.SendAsync("bill", null);
            Lines.Clear();
            if (!reply.Ok)
            {
                Available = false;
                Message = reply.Status == 401
                    ? "Your bill is shown here when you sign in before playing. For a walk-in session, ask the counter for your bill."
                    : reply.Message ?? "Your bill is not available right now.";
                return;
            }
            using var doc = JsonDocument.Parse(reply.BodyJson);
            var root = doc.RootElement;
            var currency = root.TryGetProperty("currency", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() ?? "INR" : "INR";
            foreach (var line in root.GetProperty("lines").EnumerateArray())
            {
                var status = line.GetProperty("status").GetString() ?? "DUE";
                Lines.Add(new BillLineCard(line.GetProperty("description").GetString() ?? "Charge", Money(line.GetProperty("amount").GetDecimal(), currency), status,
                    status is "DUE" or "PART PAID"));
            }
            var due = root.GetProperty("due").GetDecimal();
            TotalText = Money(root.GetProperty("total").GetDecimal(), currency);
            PaidText = Money(root.GetProperty("paid").GetDecimal(), currency);
            DueText = Money(due, currency);
            HasDue = due > 0;
            WalletText = Money(root.GetProperty("walletBalance").GetDecimal(), currency);
            var package = root.TryGetProperty("packageName", out var p) ? p.GetString() : null;
            var ends = root.TryGetProperty("endsAtUtc", out var e) && e.ValueKind == JsonValueKind.String && e.TryGetDateTime(out var end)
                ? _time(DateTime.SpecifyKind(end.ToUniversalTime(), DateTimeKind.Utc)) : null;
            SessionText = ends is null ? package ?? "Gaming session" : $"{package ?? "Gaming session"} • ends at {ends}";
            Message = HasDue ? "Part of your bill is still due. Please pay at the counter before you leave." : "Everything is paid. Enjoy your game!";
            Available = true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            Available = false;
            Message = "Your bill could not be read. Please ask at the counter.";
        }
        finally { Busy = false; }
    }

    private static string Money(decimal amount, string currency) =>
        currency == "INR" ? "\u20B9" + amount.ToString("0.00", CultureInfo.InvariantCulture) : $"{amount.ToString("0.00", CultureInfo.InvariantCulture)} {currency}";
}
