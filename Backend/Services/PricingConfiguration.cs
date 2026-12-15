using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GamingCafe.Api.Interfaces;

namespace GamingCafe.Api.Services;

/// <summary>Persisted billing settings. None of them has a default; an owner must set them.</summary>
public static class BillingSettingKeys
{
    public const string TaxPercent = "billing.tax_percent";
    public const string TaxMethod = "billing.tax_method";
    public const string ZeroTaxApproved = "billing.tax_zero_rate_approved";
    public const string QuoteValidityMinutes = "billing.quote_validity_minutes";

    public static bool IsBillingKey(string key) =>
        key is TaxPercent or TaxMethod or ZeroTaxApproved or QuoteValidityMinutes;
}

public static class TaxMethods
{
    public const string Inclusive = "INCLUSIVE";
    public const string Exclusive = "EXCLUSIVE";
}

public static class QuoteStatuses
{
    public const string Issued = "ISSUED";
    public const string Consumed = "CONSUMED";
}

public static class CustomerTypes
{
    public const string Guest = "GUEST";
    public const string Registered = "REGISTERED";
}

public static class PricingLimits
{
    // A station reservation must remain bounded; longer play should use an audited extension.
    public const int MaxSessionDurationMinutes = 720;
    /// <summary>Technical limit from the database CHECK on tax_percentage_snapshot (0-100). Not a business rule.</summary>
    public const decimal MaxTaxPercent = 100m;
    /// <summary>Largest amount the NUMERIC(10,2) money columns can store.</summary>
    public const decimal MaxStorableAmount = 99_999_999.99m;
    public const int MaxQuoteValidityMinutes = 1440;
}

public sealed record TaxConfiguration(decimal TaxPercent, string TaxMethod);

public sealed record BillingSettingError(string SettingKey, string Message);

/// <summary>Raised when persisted pricing configuration is missing or invalid. Mapped to HTTP 409 with an actionable body.</summary>
public sealed class PricingConfigurationException : InvalidOperationException
{
    public const string ErrorCode = "PRICING_CONFIGURATION_INVALID";
    public IReadOnlyList<BillingSettingError> Errors { get; }

    public PricingConfigurationException(IReadOnlyList<BillingSettingError> errors)
        : base(string.Join(" ", errors.Select(e => e.Message)))
        => Errors = errors;

    public PricingConfigurationException(string settingKey, string message)
        : this(new List<BillingSettingError> { new(settingKey, message) }) { }

    public object ToResponse() => new { message = Message, code = ErrorCode, errors = Errors };
}

/// <summary>Validation shared by the settings API (on write) and the pricing engine (on read).</summary>
public static class BillingSettingsValidator
{
    public static string? ValidateTaxPercent(string? json, bool zeroApproved, out decimal value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(json))
            return $"The tax rate is not set. A super administrator must set {BillingSettingKeys.TaxPercent} in Settings before sessions can be priced.";
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Number || !doc.RootElement.TryGetDecimal(out value))
                return $"{BillingSettingKeys.TaxPercent} must be a JSON number, for example 12.5.";
        }
        catch (JsonException) { return $"{BillingSettingKeys.TaxPercent} must be a JSON number, for example 12.5."; }

        if (value < 0) return $"{BillingSettingKeys.TaxPercent} cannot be negative.";
        if (value > PricingLimits.MaxTaxPercent) return $"{BillingSettingKeys.TaxPercent} cannot be greater than {PricingLimits.MaxTaxPercent}.";
        if (decimal.Round(value, 2) != value) return $"{BillingSettingKeys.TaxPercent} can have at most two decimal places.";
        if (value == 0 && !zeroApproved)
            return $"A zero tax rate is only accepted when {BillingSettingKeys.ZeroTaxApproved} is set to true by a super administrator.";
        return null;
    }

    public static string? ValidateTaxMethod(string? json, out string method)
    {
        method = string.Empty;
        if (string.IsNullOrWhiteSpace(json))
            return $"The tax method is not set. A super administrator must set {BillingSettingKeys.TaxMethod} to \"{TaxMethods.Inclusive}\" or \"{TaxMethods.Exclusive}\".";
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.String)
                method = doc.RootElement.GetString() ?? string.Empty;
        }
        catch (JsonException) { }
        return method is TaxMethods.Inclusive or TaxMethods.Exclusive
            ? null
            : $"{BillingSettingKeys.TaxMethod} must be the JSON string \"{TaxMethods.Inclusive}\" or \"{TaxMethods.Exclusive}\".";
    }

    public static string? ValidateBoolean(string key, string? json, out bool value)
    {
        value = false;
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                value = doc.RootElement.GetBoolean();
                return null;
            }
        }
        catch (JsonException) { }
        return $"{key} must be the JSON value true or false.";
    }

    public static string? ValidateQuoteValidity(string? json, out int minutes)
    {
        minutes = 0;
        if (string.IsNullOrWhiteSpace(json))
            return $"Quote validity is not set. A super administrator must set {BillingSettingKeys.QuoteValidityMinutes} before binding quotes can be issued.";
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Number && doc.RootElement.TryGetInt32(out minutes)
                && minutes >= 1 && minutes <= PricingLimits.MaxQuoteValidityMinutes)
                return null;
        }
        catch (JsonException) { }
        return $"{BillingSettingKeys.QuoteValidityMinutes} must be a whole number of minutes between 1 and {PricingLimits.MaxQuoteValidityMinutes}.";
    }

    /// <summary>Validates a single setting about to be written. currentZeroApproved is the stored approval flag.</summary>
    public static string? ValidateForWrite(string key, string jsonValue, bool currentZeroApproved) => key switch
    {
        BillingSettingKeys.TaxPercent => ValidateTaxPercent(jsonValue, currentZeroApproved, out _),
        BillingSettingKeys.TaxMethod => ValidateTaxMethod(jsonValue, out _),
        BillingSettingKeys.ZeroTaxApproved => string.IsNullOrWhiteSpace(jsonValue)
            ? $"{key} must be the JSON value true or false."
            : ValidateBoolean(key, jsonValue, out _),
        BillingSettingKeys.QuoteValidityMinutes => ValidateQuoteValidity(jsonValue, out _),
        _ => null
    };
}

public sealed class BillingConfigurationStatus
{
    public bool IsValid { get; init; }
    public decimal? TaxPercent { get; init; }
    public string? TaxMethod { get; init; }
    public bool ZeroTaxApproved { get; init; }
    public int? QuoteValidityMinutes { get; init; }
    public IReadOnlyList<BillingSettingError> Errors { get; init; } = Array.Empty<BillingSettingError>();
    public IReadOnlyList<BillingSettingError> Warnings { get; init; } = Array.Empty<BillingSettingError>();
}

public interface ITaxConfigurationProvider
{
    /// <summary>Reads and validates the persisted tax configuration; throws <see cref="PricingConfigurationException"/>.</summary>
    Task<TaxConfiguration> GetRequiredAsync(CancellationToken ct = default);
    Task<int> GetRequiredQuoteValidityMinutesAsync(CancellationToken ct = default);
    Task<BillingConfigurationStatus> GetStatusAsync(CancellationToken ct = default);
}

public sealed class TaxConfigurationProvider : ITaxConfigurationProvider
{
    private readonly ISystemSettingsRepository _settings;
    public TaxConfigurationProvider(ISystemSettingsRepository settings) => _settings = settings;

    public async Task<TaxConfiguration> GetRequiredAsync(CancellationToken ct = default)
    {
        var status = await GetStatusAsync(ct);
        var taxErrors = status.Errors.Where(e => e.SettingKey != BillingSettingKeys.QuoteValidityMinutes).ToList();
        if (taxErrors.Count > 0) throw new PricingConfigurationException(taxErrors);
        return new TaxConfiguration(status.TaxPercent!.Value, status.TaxMethod!);
    }

    public async Task<int> GetRequiredQuoteValidityMinutesAsync(CancellationToken ct = default)
    {
        var json = await _settings.GetSettingValueAsync(BillingSettingKeys.QuoteValidityMinutes, ct);
        var error = BillingSettingsValidator.ValidateQuoteValidity(json, out var minutes);
        if (error != null) throw new PricingConfigurationException(BillingSettingKeys.QuoteValidityMinutes, error);
        return minutes;
    }

    public async Task<BillingConfigurationStatus> GetStatusAsync(CancellationToken ct = default)
    {
        var errors = new List<BillingSettingError>();
        var warnings = new List<BillingSettingError>();

        var zeroError = BillingSettingsValidator.ValidateBoolean(BillingSettingKeys.ZeroTaxApproved,
            await _settings.GetSettingValueAsync(BillingSettingKeys.ZeroTaxApproved, ct), out var zeroApproved);
        if (zeroError != null) errors.Add(new(BillingSettingKeys.ZeroTaxApproved, zeroError));

        var taxError = BillingSettingsValidator.ValidateTaxPercent(
            await _settings.GetSettingValueAsync(BillingSettingKeys.TaxPercent, ct), zeroApproved, out var taxPercent);
        if (taxError != null) errors.Add(new(BillingSettingKeys.TaxPercent, taxError));

        var methodError = BillingSettingsValidator.ValidateTaxMethod(
            await _settings.GetSettingValueAsync(BillingSettingKeys.TaxMethod, ct), out var method);
        if (methodError != null) errors.Add(new(BillingSettingKeys.TaxMethod, methodError));

        var quoteError = BillingSettingsValidator.ValidateQuoteValidity(
            await _settings.GetSettingValueAsync(BillingSettingKeys.QuoteValidityMinutes, ct), out var validity);
        if (quoteError != null) warnings.Add(new(BillingSettingKeys.QuoteValidityMinutes, quoteError));

        return new BillingConfigurationStatus
        {
            IsValid = errors.Count == 0,
            TaxPercent = taxError == null ? taxPercent : null,
            TaxMethod = methodError == null ? method : null,
            ZeroTaxApproved = zeroApproved,
            QuoteValidityMinutes = quoteError == null ? validity : null,
            Errors = errors,
            Warnings = warnings
        };
    }
}
