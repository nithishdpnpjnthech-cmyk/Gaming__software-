using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;

namespace GamingCafe.LockScreen.ViewModels;

/// <summary>One "add time" choice: price and whether it fits before the next reservation (and why not).</summary>
public sealed record ExtensionChoice(int Minutes, string Label, string Price, bool Available, string? UnavailableReason, bool IsLongestPossible)
{
    public bool HasReason => !string.IsNullOrEmpty(UnavailableReason);
    public string ButtonText => $"ADD {Label}";
}

/// <summary>
/// The in-session "add time" popup. A signed-in customer pays from the wallet; when a reservation follows, the popup explains the
/// limit (latest end, how many minutes still fit, the longest possible choice and free stations by name). A customer who is not
/// signed in is offered the counter request instead. A retry of the same choice reuses its request key (never extended twice).
/// </summary>
public sealed class CustomerExtensionViewModel(ICustomerPortal portal, Func<DateTime, string>? formatLocalTime = null) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private readonly Func<DateTime, string> _time = formatLocalTime ?? (utc => utc.ToLocalTime().ToString("h:mm tt", CultureInfo.InvariantCulture));
    private string? _key;
    private int _keyMinutes;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public ObservableCollection<ExtensionChoice> Choices { get; } = new();
    private bool _busy; public bool Busy { get => _busy; private set => Set(ref _busy, value); }
    private string? _error; public string? Error { get => _error; private set => Set(ref _error, value); }
    private string? _info; public string? Info { get => _info; private set => Set(ref _info, value); }
    private string? _restriction; public string? Restriction { get => _restriction; private set => Set(ref _restriction, value); }
    private string? _limitDetail; public string? LimitDetail { get => _limitDetail; private set => Set(ref _limitDetail, value); }
    private string? _alternatives; public string? Alternatives { get => _alternatives; private set => Set(ref _alternatives, value); }
    private string _walletText = string.Empty; public string WalletText { get => _walletText; private set => Set(ref _walletText, value); }
    private bool _needsSignIn; public bool NeedsSignIn { get => _needsSignIn; private set => Set(ref _needsSignIn, value); }
    private bool _extended; public bool Extended { get => _extended; private set => Set(ref _extended, value); }

    public Task LoadAsync() => RunAsync(LoadCoreAsync);

    private async Task LoadCoreAsync()
    {
        var reply = await portal.SendAsync("extension_options", null);
        Choices.Clear(); Restriction = null; LimitDetail = null; Alternatives = null; WalletText = string.Empty;
        if (reply.Status == 401)
        {
            NeedsSignIn = true;
            Info = "Sign in on the Lock Screen before your session to pay for extra time from your wallet, or ask the counter for more time.";
            return;
        }
        NeedsSignIn = false;
        if (!reply.Ok) { Error = reply.Message ?? "Extension options are not available right now."; return; }

        using var doc = JsonDocument.Parse(reply.BodyJson);
        var root = doc.RootElement;
        var currency = root.TryGetProperty("currency", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() ?? "INR" : "INR";
        WalletText = $"Wallet balance: {Money(root.GetProperty("walletBalance").GetDecimal(), currency)}";
        if (root.TryGetProperty("maxAdditionalMinutes", out var max) && max.ValueKind == JsonValueKind.Number)
        {
            var minutes = max.GetInt32();
            var buffer = root.TryGetProperty("preparationBufferMinutes", out var b) && b.ValueKind == JsonValueKind.Number ? b.GetInt32() : 0;
            var latest = root.TryGetProperty("latestEndUtc", out var l) && l.ValueKind == JsonValueKind.String && l.TryGetDateTime(out var t)
                ? _time(DateTime.SpecifyKind(t.ToUniversalTime(), DateTimeKind.Utc)) : null;
            Restriction = minutes == 0
                ? "This PC is reserved right after your session, so it cannot be extended."
                : $"This PC is reserved after your session. You can add up to {minutes} minutes.";
            LimitDetail = latest is null ? null : $"Latest end: {latest} (includes {buffer} minutes to prepare the PC for the next player).";
        }
        if (root.TryGetProperty("alternativeStations", out var alt) && alt.ValueKind == JsonValueKind.Array && alt.GetArrayLength() > 0)
            Alternatives = $"Free now for longer play: {string.Join(", ", alt.EnumerateArray().Select(a => a.GetString()))}. Ask the counter to move your session.";
        foreach (var o in root.GetProperty("options").EnumerateArray())
        {
            var m = o.GetProperty("minutes").GetInt32();
            Choices.Add(new ExtensionChoice(m, m % 60 == 0 ? $"{m / 60} H" : $"{m} MIN", Money(o.GetProperty("price").GetDecimal(), currency),
                o.GetProperty("available").GetBoolean(),
                o.TryGetProperty("unavailableReason", out var why) && why.ValueKind == JsonValueKind.String ? why.GetString() : null,
                o.TryGetProperty("isLongestPossible", out var lp) && lp.ValueKind == JsonValueKind.True));
        }
    }

    public Task ExtendAsync(int minutes) => RunAsync(async () =>
    {
        if (_key is null || _keyMinutes != minutes) { _key = Guid.NewGuid().ToString("N"); _keyMinutes = minutes; }
        var reply = await portal.SendAsync("extend_session", new { minutes, idempotencyKey = _key });
        if (!reply.Ok)
        {
            Error = reply.Message ?? "The extra time could not be added.";
            if (reply.Status is 409 or 400) { _key = null; await LoadCoreAsync(); }
            return; // 402 keeps the key: retrying the same choice only completes the payment
        }
        _key = null;
        Extended = true;
        using var doc = JsonDocument.Parse(reply.BodyJson);
        var end = doc.RootElement.TryGetProperty("newEndUtc", out var e) && e.TryGetDateTime(out var t) ? _time(DateTime.SpecifyKind(t.ToUniversalTime(), DateTimeKind.Utc)) : null;
        Info = end is null ? $"Added {minutes} minutes. Have fun!" : $"Added {minutes} minutes. Your session now ends at {end}.";
    });

    private async Task RunAsync(Func<Task> action)
    {
        if (Busy) return;
        Busy = true; Error = null; Info = null;
        try { await action(); }
        catch (Exception) { Error = "Something went wrong. Please try again or ask at the counter."; }
        finally { Busy = false; }
    }

    private static string Money(decimal amount, string currency) =>
        currency == "INR" ? "\u20B9" + amount.ToString("0.00", CultureInfo.InvariantCulture) : $"{amount.ToString("0.00", CultureInfo.InvariantCulture)} {currency}";
}
