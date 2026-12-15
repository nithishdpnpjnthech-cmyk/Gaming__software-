using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;

namespace GamingCafe.LockScreen.ViewModels;

/// <summary>A reply relayed by the Agent: HTTP-like status and the JSON body (the session token is never included).</summary>
public sealed record CustomerPortalReply(int Status, string BodyJson)
{
    public bool Ok => Status == 200;
    public string? Message => Read("message");
    public string? Code => Read("code");
    public string? Read(string property)
    {
        try
        {
            using var doc = JsonDocument.Parse(BodyJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }
        catch (JsonException) { return null; }
    }
}

/// <summary>Sends one customer operation to the Agent (which relays it to the server) and waits for the reply.</summary>
public interface ICustomerPortal
{
    Task<CustomerPortalReply> SendAsync(string operation, object? body);
}

public enum CustomerAccountStep { SignIn, Register, Otp, RecoveryStart, RecoveryComplete, SignedIn }

/// <summary>One gaming package card: what it costs and whether it can be started here now (and why not).</summary>
public sealed record PackageCard(Guid PackageId, string Name, string Duration, string Price, bool Available, string? UnavailableReason)
{
    public bool HasReason => !string.IsNullOrEmpty(UnavailableReason);
}

/// <summary>
/// Customer sign-in, registration, OTP and recovery on the Lock Screen. Passwords are passed straight through to the Agent
/// and never kept in properties. Signing in does not unlock the PC: gaming access still requires a paid session.
/// </summary>
public sealed class CustomerAccountViewModel(ICustomerPortal portal, Func<TimeSpan, Task>? delay = null) : INotifyPropertyChanged
{
    /// <summary>How long the screen waits for the server's verdict (its unlock deadline is 90 s; it re-checks every 5 s).</summary>
    public static readonly TimeSpan ActivationWaitLimit = TimeSpan.FromSeconds(150);
    private static readonly TimeSpan ActivationPollInterval = TimeSpan.FromSeconds(2);
    private readonly Func<TimeSpan, Task> _delay = delay ?? (d => Task.Delay(d));
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        if (name == nameof(Step)) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StepTitle)));
    }

    private CustomerAccountStep _step = CustomerAccountStep.SignIn;
    public CustomerAccountStep Step { get => _step; private set => Set(ref _step, value); }
    private bool _busy;
    public bool Busy { get => _busy; private set => Set(ref _busy, value); }
    private string? _error;
    public string? Error { get => _error; private set => Set(ref _error, value); }
    private string? _info;
    public string? Info { get => _info; private set => Set(ref _info, value); }
    private string _maskedMobile = string.Empty;
    public string MaskedMobile { get => _maskedMobile; private set => Set(ref _maskedMobile, value); }
    private string _customerName = string.Empty;
    public string CustomerName { get => _customerName; private set => Set(ref _customerName, value); }
    private DateTime _resendAvailableAtUtc;
    public DateTime ResendAvailableAtUtc { get => _resendAvailableAtUtc; private set => Set(ref _resendAvailableAtUtc, value); }

    public ObservableCollection<PackageCard> Packages { get; } = new();
    private string _walletText = string.Empty;
    public string WalletText { get => _walletText; private set => Set(ref _walletText, value); }
    private string? _restriction;
    public string? Restriction { get => _restriction; private set => Set(ref _restriction, value); }
    private bool _sessionStarted;
    public bool SessionStarted { get => _sessionStarted; private set => Set(ref _sessionStarted, value); }
    private string? _startKey;
    private Guid _startPackage;

    // Plain (non-secret) form fields.
    public string Identifier { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string Mobile { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string? Email { get; set; }
    public bool AcceptTerms { get; set; }
    public string Code { get; set; } = string.Empty;

    private Guid _challengeId;
    private string _otpPurpose = "login";

    public string StepTitle => Step switch
    {
        CustomerAccountStep.SignIn => "Sign in to play",
        CustomerAccountStep.Register => "Create your player account",
        CustomerAccountStep.Otp => "Verify your mobile",
        CustomerAccountStep.RecoveryStart => "Recover your account",
        CustomerAccountStep.RecoveryComplete => "Choose a new password",
        _ => $"Welcome, {CustomerName}",
    };

    public void ShowSignIn() { Error = null; Info = null; Step = CustomerAccountStep.SignIn; }
    public void ShowRegister() { Error = null; Info = null; Step = CustomerAccountStep.Register; }
    public void ShowRecovery() { Error = null; Info = null; Step = CustomerAccountStep.RecoveryStart; }

    public Task SignInAsync(string password) => RunAsync(async () =>
    {
        if (string.IsNullOrWhiteSpace(Identifier) || string.IsNullOrEmpty(password)) { Error = "Enter your username or mobile number and your password."; return; }
        var reply = await portal.SendAsync("login", new { identifier = Identifier.Trim(), password });
        if (reply.Ok) EnterOtp(reply, "login"); else Error = reply.Message ?? "Sign-in failed.";
    });

    public Task RegisterAsync(string password, string confirmPassword) => RunAsync(async () =>
    {
        if (!AcceptTerms) { Error = "Accept the terms and privacy notice to continue."; return; }
        if (password != confirmPassword) { Error = "The passwords do not match."; return; }
        var reply = await portal.SendAsync("register", new
        {
            fullName = FullName.Trim(), mobile = Mobile.Trim(), username = Username.Trim(), password, confirmPassword,
            email = string.IsNullOrWhiteSpace(Email) ? null : Email.Trim(), acceptTerms = AcceptTerms,
        });
        if (reply.Ok) EnterOtp(reply, "register"); else Error = reply.Message ?? "Registration failed.";
    });

    public Task StartRecoveryAsync() => RunAsync(async () =>
    {
        if (string.IsNullOrWhiteSpace(Identifier)) { Error = "Enter your username or mobile number."; return; }
        var reply = await portal.SendAsync("recovery", new { identifier = Identifier.Trim() });
        if (!reply.Ok) { Error = reply.Message ?? "Recovery is not available right now."; return; }
        EnterOtp(reply, "recovery");
        Step = CustomerAccountStep.RecoveryComplete;
        Info = "If an account exists, a code was sent to its registered mobile number.";
    });

    public Task VerifyAsync() => RunAsync(async () =>
    {
        var code = Code.Trim();
        if (code.Length != 6) { Error = "Enter the 6-digit code."; return; }
        var reply = await portal.SendAsync(_otpPurpose == "register" ? "register_verify" : "login_verify", new { challengeId = _challengeId, code });
        if (!reply.Ok) { Error = reply.Message ?? "The code was not accepted."; return; }
        CustomerName = ReadCustomerName(reply.BodyJson) ?? "Player";
        Code = string.Empty;
        Step = CustomerAccountStep.SignedIn;
        Info = "You are signed in. Choose a package to start playing.";
        await LoadOffersCoreAsync();
    });

    public Task LoadOffersAsync() => RunAsync(LoadOffersCoreAsync);

    private async Task LoadOffersCoreAsync()
    {
        var reply = await portal.SendAsync("offers", null);
        if (!reply.Ok) { Error = reply.Message ?? "Packages could not be loaded."; return; }
        using var doc = JsonDocument.Parse(reply.BodyJson);
        var root = doc.RootElement;
        var currency = root.TryGetProperty("currency", out var cur) ? cur.GetString() ?? "INR" : "INR";
        var balance = root.TryGetProperty("walletBalance", out var bal) && bal.TryGetDecimal(out var b) ? b : 0m;
        WalletText = $"Wallet balance: {Money(balance, currency)}";
        Restriction = root.TryGetProperty("restriction", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
        Packages.Clear();
        if (root.TryGetProperty("packages", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var p in list.EnumerateArray())
            {
                var minutes = p.GetProperty("durationMinutes").GetInt32();
                Packages.Add(new PackageCard(p.GetProperty("packageId").GetGuid(), p.GetProperty("name").GetString() ?? "Package",
                    minutes % 60 == 0 ? $"{minutes / 60} h" : $"{minutes} min", Money(p.GetProperty("price").GetDecimal(), currency),
                    p.GetProperty("available").GetBoolean(),
                    p.TryGetProperty("unavailableReason", out var why) && why.ValueKind == JsonValueKind.String ? why.GetString() : null));
            }
    }

    /// <summary>Starts the package, paid from the wallet. A retry of the same choice reuses its request key (never charged twice).</summary>
    public Task StartPackageAsync(Guid packageId) => RunAsync(async () =>
    {
        if (_startKey is null || _startPackage != packageId) { _startKey = Guid.NewGuid().ToString("N"); _startPackage = packageId; }
        var reply = await portal.SendAsync("start_session", new { packageId, idempotencyKey = _startKey });
        if (!reply.Ok)
        {
            Error = reply.Message ?? "The session could not be started.";
            if (reply.Status is 402 or 409) { _startKey = null; await LoadOffersCoreAsync(); }
            return;
        }
        _startKey = null;
        var sessionId = Guid.TryParse(reply.Read("sessionId"), out var sid) ? sid : Guid.Empty;
        var status = reply.Read("activationStatus") ?? "ACTIVE";
        if (status == "ACTIVATING" && sessionId != Guid.Empty) await WaitForActivationAsync(sessionId);
        else ShowActivation(status, null);
    });

    /// <summary>
    /// Paid, now waiting for the server to confirm the PC unlocked. If it cannot be unlocked the server refunds the wallet and
    /// cancels the session by itself; this only reports the outcome (and never retries the payment).
    /// </summary>
    private async Task WaitForActivationAsync(Guid sessionId)
    {
        Info = "Payment received. Unlocking your PC...";
        var waited = TimeSpan.Zero;
        while (waited < ActivationWaitLimit)
        {
            await _delay(ActivationPollInterval);
            waited += ActivationPollInterval;
            CustomerPortalReply reply;
            try { reply = await portal.SendAsync("activation_status", new { sessionId }); }
            catch (Exception) { continue; } // Agent briefly unreachable: keep waiting
            if (!reply.Ok) continue;
            var status = reply.Read("status") ?? "ACTIVATING";
            if (status == "ACTIVATING") continue;
            ShowActivation(status, reply.Message);
            return;
        }
        Error = "We could not confirm that your PC unlocked. If it stays locked, your payment is refunded to your wallet automatically. Please ask at the counter.";
    }

    private void ShowActivation(string status, string? message)
    {
        switch (status)
        {
            case "ACTIVE":
                SessionStarted = true;
                Info = message ?? "Your session has started. The PC unlocks in a moment. Have a great game!";
                break;
            case "REFUNDED":
                SessionStarted = false;
                Error = message ?? "Your PC could not be unlocked, so the session was cancelled and your payment was refunded to your wallet.";
                break;
            default:
                SessionStarted = false;
                Error = message ?? "Your PC could not be unlocked. Staff have been alerted. Please ask at the counter.";
                break;
        }
    }

    private static string Money(decimal amount, string currency) =>
        currency == "INR" ? "\u20B9" + amount.ToString("0.00", CultureInfo.InvariantCulture) : $"{amount.ToString("0.00", CultureInfo.InvariantCulture)} {currency}";

    public Task CompleteRecoveryAsync(string newPassword, string confirmPassword) => RunAsync(async () =>
    {
        var reply = await portal.SendAsync("recovery_complete", new { challengeId = _challengeId, code = Code.Trim(), newPassword, confirmPassword });
        if (!reply.Ok) { Error = reply.Message ?? "The password could not be changed."; return; }
        Code = string.Empty;
        Step = CustomerAccountStep.SignIn;
        Info = reply.Message ?? "Password changed. Sign in with the new password.";
    });

    public Task ResendAsync() => RunAsync(async () =>
    {
        if (DateTime.UtcNow < ResendAvailableAtUtc) { Error = "Please wait before requesting a new code."; return; }
        var reply = await portal.SendAsync("resend", new { challengeId = _challengeId });
        if (!reply.Ok) { Error = reply.Message ?? "A new code could not be sent."; return; }
        ResendAvailableAtUtc = ReadTime(reply, "resendAvailableAtUtc") ?? DateTime.UtcNow.AddSeconds(30);
        Info = "A new code was sent.";
    });

    public Task SignOutAsync() => RunAsync(async () =>
    {
        await portal.SendAsync("logout", new { });
        CustomerName = string.Empty;
        Step = CustomerAccountStep.SignIn;
        Info = "Signed out.";
    });

    /// <summary>The gaming session ended (Agent signed the customer out): show the sign-in form again.</summary>
    public void ResetForNextCustomer()
    {
        CustomerName = string.Empty; Code = string.Empty; Identifier = string.Empty; FullName = string.Empty; Mobile = string.Empty;
        Username = string.Empty; Email = null; AcceptTerms = false; Error = null; Info = null; _challengeId = Guid.Empty;
        Packages.Clear(); WalletText = string.Empty; Restriction = null; SessionStarted = false; _startKey = null;
        Step = CustomerAccountStep.SignIn;
    }

    private void EnterOtp(CustomerPortalReply reply, string purpose)
    {
        _otpPurpose = purpose;
        _challengeId = Guid.TryParse(reply.Read("challengeId"), out var id) ? id : Guid.Empty;
        MaskedMobile = reply.Read("maskedMobile") ?? "your mobile number";
        ResendAvailableAtUtc = ReadTime(reply, "resendAvailableAtUtc") ?? DateTime.UtcNow.AddSeconds(30);
        Code = string.Empty;
        Step = CustomerAccountStep.Otp;
        Info = $"We sent a 6-digit code to {MaskedMobile}.";
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (Busy) return;
        Busy = true; Error = null; Info = null;
        try { await action(); }
        catch (Exception) { Error = "Something went wrong. Please try again or ask at the counter."; }
        finally { Busy = false; }
    }

    private static DateTime? ReadTime(CustomerPortalReply reply, string property) =>
        DateTime.TryParse(reply.Read(property), null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var t) ? t : null;

    private static string? ReadCustomerName(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("customer", out var c) && c.TryGetProperty("name", out var n) ? n.GetString() : null;
        }
        catch (JsonException) { return null; }
    }
}
