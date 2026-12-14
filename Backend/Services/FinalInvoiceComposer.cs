using System.Globalization;
using GamingCafe.Api.Models;
using GamingCafe.Shared.Constants;

namespace GamingCafe.Api.Services;

/// <summary>The outcome of composing a final invoice: either the invoice, or the reasons the session is not eligible.</summary>
internal sealed record FinalInvoiceComposition(SessionFinalInvoice? Invoice, IReadOnlyList<string> Errors)
{
    public bool IsEligible => Invoice is not null;
}

/// <summary>
/// Builds the single final invoice of a completed session from its issued invoices (M02).
/// Pure: no database access, so the same rules apply on the session-completion path and the API path.
/// Amounts come from the invoices' pricing snapshots (purchased-duration billing); nothing is re-priced
/// at today's rates and no price or tax rate is hard-coded. Each line keeps its invoice's tax snapshot (rate and
/// INCLUSIVE or EXCLUSIVE method; invoices from before tax methods existed are INCLUSIVE) and its tax is
/// recomputed with <see cref="PricingCalculator.ApplyTax"/>, which must reproduce the invoice total.
/// </summary>
internal static class FinalInvoiceComposer
{
    private const string CancelledInvoice = "CANCELLED";

    internal static FinalInvoiceComposition Compose(
        GamingSession session,
        SessionInvoiceFinalization? finalization,
        IReadOnlyCollection<SessionInvoice> invoices,
        DateTime finalizedAtUtc,
        Guid? finalizedByUserId,
        string source)
    {
        var errors = new List<string>();
        if (session.SessionStatus != SessionStatuses.Completed)
            errors.Add($"Session is {session.SessionStatus}; only a completed session can be finalized.");
        if (session.ActualEndTimeUtc is null)
            errors.Add("Session has no recorded end time.");
        if (finalization is null)
            errors.Add("Session has no completion record (session_invoice_finalizations); it was not completed through the session lifecycle.");
        else
        {
            if (finalization.SessionId != session.Id)
                errors.Add("The completion record belongs to a different session.");
            if (finalization.TerminalStatus != SessionStatuses.Completed)
                errors.Add($"Session completion record is {finalization.TerminalStatus}; only a completed session can be finalized.");
            var recorded = finalization.InvoiceIds.ToHashSet();
            var present = invoices.Where(i => i.SessionId == session.Id).Select(i => i.Id).ToHashSet();
            if (!recorded.SetEquals(present))
                errors.Add("The session's invoices differ from those recorded when the session completed.");
        }
        if (invoices.Any(i => i.SessionId != session.Id))
            errors.Add("An invoice of another session was supplied.");

        var billable = invoices.Where(i => i.SessionId == session.Id && i.InvoiceStatus != CancelledInvoice)
            .OrderBy(i => i.CreatedAtUtc).ThenBy(i => i.Id).ToList();
        if (billable.Count == 0)
            errors.Add("Session has no billable invoice.");

        var currencies = billable.Select(i => i.Currency).Distinct(StringComparer.Ordinal).ToList();
        if (currencies.Count > 1)
            errors.Add("Session invoices use more than one currency.");
        foreach (var invoice in billable)
            errors.AddRange(ValidateInvoice(invoice));

        if (errors.Count > 0)
            return new(null, errors);

        var firstInvoiceId = invoices.Where(i => i.SessionId == session.Id)
            .OrderBy(i => i.CreatedAtUtc).ThenBy(i => i.Id).First().Id;
        var finalInvoiceId = Guid.NewGuid();
        var lines = new List<SessionFinalInvoiceLine>(billable.Count);
        var extensionNumber = 0;
        foreach (var invoice in billable)
        {
            var isSession = invoice.Id == firstInvoiceId;
            var rate = invoice.TaxPercentageSnapshot!.Value;
            var method = TaxMethodOf(invoice);
            var (tax, _) = PricingCalculator.ApplyTax(invoice.Subtotal - invoice.DiscountAmount, rate, method);
            lines.Add(new SessionFinalInvoiceLine
            {
                FinalInvoiceId = finalInvoiceId,
                LineNumber = lines.Count + 1,
                SourceInvoiceId = invoice.Id,
                SourceInvoiceNumber = invoice.InvoiceNumber,
                LineType = isSession ? SessionFinalInvoiceLine.TypeSession : SessionFinalInvoiceLine.TypeExtension,
                Description = isSession ? DescribeSession(session) : $"Session extension {++extensionNumber}",
                Quantity = 1m,
                UnitPrice = invoice.Subtotal,
                LineSubtotal = invoice.Subtotal,
                DiscountAmount = invoice.DiscountAmount,
                LineTotal = invoice.TotalAmount,
                TaxMethod = method,
                TaxPercentage = rate,
                TaxAmount = tax
            });
        }

        var completedAt = session.ActualEndTimeUtc!.Value;
        return new(new SessionFinalInvoice
        {
            Id = finalInvoiceId,
            SessionId = session.Id,
            FinalizationId = finalization!.Id,
            FinalInvoiceNumber = NumberFor(session.Id, completedAt),
            Currency = currencies[0],
            BillingPolicy = finalization.BillingPolicy,
            TaxMethod = lines.Select(l => l.TaxMethod).Distinct(StringComparer.Ordinal).Count() == 1
                ? lines[0].TaxMethod : SessionFinalInvoice.TaxMethodMixed,
            Subtotal = lines.Sum(l => l.LineSubtotal),
            DiscountAmount = lines.Sum(l => l.DiscountAmount),
            TaxAmount = lines.Sum(l => l.TaxAmount),
            TotalAmount = lines.Sum(l => l.LineTotal),
            LineCount = lines.Count,
            SessionCompletedAtUtc = completedAt,
            FinalizedAtUtc = finalizedAtUtc,
            FinalizedByUserId = finalizedByUserId,
            FinalizationSource = source,
            Lines = lines
        }, []);
    }

    /// <summary>Deterministic per session, so a retried finalization can never produce a second number.</summary>
    internal static string NumberFor(Guid sessionId, DateTime completedAtUtc) =>
        string.Create(CultureInfo.InvariantCulture,
            $"FIN-{completedAtUtc:yyyyMMdd}-{sessionId.ToString("N")[..12].ToUpperInvariant()}");

    private static IEnumerable<string> ValidateInvoice(SessionInvoice invoice)
    {
        var label = $"Invoice {invoice.InvoiceNumber}";
        if (string.IsNullOrWhiteSpace(invoice.Currency) || invoice.Currency.Length != 3)
            yield return $"{label} has no valid currency.";
        if (invoice.TaxPercentageSnapshot is not { } rate)
            yield return $"{label} has no tax rate snapshot; its tax cannot be determined.";
        else if (rate < 0 || rate > 100 || decimal.Round(rate, 2) != rate)
            yield return $"{label} has an invalid tax rate snapshot ({rate}).";
        foreach (var (name, value) in new[] { ("subtotal", invoice.Subtotal), ("discount", invoice.DiscountAmount), ("total", invoice.TotalAmount) })
        {
            if (value < 0) yield return $"{label} has a negative {name}.";
            if (decimal.Round(value, 2) != value) yield return $"{label} has a {name} with more than two decimals.";
        }
        if (invoice.DiscountAmount > invoice.Subtotal)
            yield return $"{label} has a discount larger than its subtotal.";
        var method = TaxMethodOf(invoice);
        if (method is not (TaxMethods.Inclusive or TaxMethods.Exclusive))
        {
            yield return $"{label} has an unknown tax method snapshot ({method}).";
            yield break;
        }
        if (invoice.TaxPercentageSnapshot is { } r and >= 0 and <= 100 && invoice.DiscountAmount <= invoice.Subtotal
            && PricingCalculator.ApplyTax(invoice.Subtotal - invoice.DiscountAmount, r, method).Total is var expected
            && invoice.TotalAmount != expected)
            yield return method == TaxMethods.Exclusive
                ? $"{label} total {invoice.TotalAmount} does not equal subtotal {invoice.Subtotal} minus discount {invoice.DiscountAmount} plus tax ({expected})."
                : $"{label} total {invoice.TotalAmount} does not equal subtotal {invoice.Subtotal} minus discount {invoice.DiscountAmount}.";
    }

    /// <summary>Invoices issued before tax methods were configurable carry no method; they were tax-inclusive.</summary>
    private static string TaxMethodOf(SessionInvoice invoice) => invoice.TaxMethodSnapshot ?? TaxMethods.Inclusive;

    private static string DescribeSession(GamingSession session)
    {
        var minutes = session.PackageDurationMinutesSnapshot;
        if (string.Equals(session.PricingType, PricingTypes.Package, StringComparison.OrdinalIgnoreCase))
            return Truncate($"Gaming session - package {session.PackageNameSnapshot ?? "(unnamed)"}{(minutes is int m ? $" ({m} min)" : "")}");
        return Truncate(string.Create(CultureInfo.InvariantCulture,
            $"Gaming session - {session.AppliedRateName}{(minutes is int m2 ? $", {m2} min" : "")} at {session.AppliedHourlyRate:0.00}/h"));
    }

    private static string Truncate(string text) => text.Length <= 200 ? text : text[..200];
}
