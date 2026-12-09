using System.Text.Json;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GamingCafe.Api.Services;

/// <summary>The session exists but cannot be finalized yet; <see cref="Reasons"/> says why.</summary>
public sealed class FinalInvoiceNotEligibleException(IReadOnlyList<string> reasons)
    : InvalidOperationException("The session is not eligible for a final invoice: " + string.Join(" ", reasons))
{
    public IReadOnlyList<string> Reasons { get; } = reasons;
}

/// <summary>
/// M02: reads and creates the single final invoice of a completed session. Normally the invoice is
/// created in the session-completion transaction; this service also creates it on request (for a
/// session whose automatic finalization was deferred) and answers repeated or concurrent requests
/// with the one invoice that exists.
/// </summary>
public sealed class InvoiceFinalizationService(GamingCafeDbContext db, ILogger<InvoiceFinalizationService> logger)
{
    public sealed record FinalizationResult(SessionFinalInvoice Invoice, bool Created);

    private static readonly HashSet<string> UniqueConstraints =
    [
        "uq_session_final_invoices_session", "uq_session_final_invoices_finalization",
        "uq_session_final_invoices_number", "uq_session_final_invoice_lines_source"
    ];

    public async Task<SessionFinalInvoice?> GetAsync(Guid sessionId, CancellationToken ct)
    {
        var invoice = await db.SessionFinalInvoices.AsNoTracking().Include(f => f.Lines)
            .FirstOrDefaultAsync(f => f.SessionId == sessionId, ct);
        invoice?.Lines.Sort((a, b) => a.LineNumber.CompareTo(b.LineNumber));
        return invoice;
    }

    /// <summary>
    /// Returns the session's final invoice, creating it if it does not exist yet. Idempotent: a repeated or
    /// concurrent request returns the same invoice with <c>Created = false</c>. Creation is one transaction;
    /// any failure rolls back the header and all lines.
    /// </summary>
    public async Task<FinalizationResult> FinalizeAsync(Guid sessionId, Guid actorUserId, CancellationToken ct)
    {
        if (actorUserId == Guid.Empty) throw new ArgumentException("A staff identity is required.", nameof(actorUserId));
        if (await GetAsync(sessionId, ct) is { } existing) return new(existing, false);

        var postgres = db.Database.IsNpgsql();
        await using var transaction = postgres ? await db.Database.BeginTransactionAsync(ct) : null;
        try
        {
            // Serialize finalization per session: concurrent requests (and the completion transaction,
            // which updates this row) wait here, then see the invoice the first one created.
            if (postgres)
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM gaming_sessions WHERE id = {sessionId} FOR UPDATE", ct);
            var session = await db.GamingSessions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sessionId, ct)
                ?? throw new KeyNotFoundException("Session not found.");
            if (await GetAsync(sessionId, ct) is { } created) return new(created, false);

            var finalization = await db.Set<SessionInvoiceFinalization>().AsNoTracking()
                .FirstOrDefaultAsync(f => f.SessionId == sessionId, ct);
            var invoices = await db.SessionInvoices.AsNoTracking().Where(i => i.SessionId == sessionId).ToListAsync(ct);
            var now = DateTime.UtcNow;
            var composition = FinalInvoiceComposer.Compose(session, finalization, invoices, now, actorUserId, SessionFinalInvoice.SourceApi);
            if (composition.Invoice is not { } invoice)
                throw new FinalInvoiceNotEligibleException(composition.Errors);

            db.SessionFinalInvoices.Add(invoice);
            db.AuditLogs.Add(new AuditLog
            {
                UserId = actorUserId,
                Action = "FINAL_INVOICE_CREATED",
                TargetType = "SessionFinalInvoice",
                TargetId = invoice.Id,
                Details = JsonSerializer.Serialize(new
                {
                    sessionId, invoice.FinalInvoiceNumber, invoice.TotalAmount, invoice.TaxAmount, invoice.LineCount, source = invoice.FinalizationSource
                }),
                OccurredAt = now
            });
            await db.SaveChangesAsync(ct);
            if (transaction is not null) await transaction.CommitAsync(ct);
            return new(invoice, true);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } unique
                                           && UniqueConstraints.Contains(unique.ConstraintName ?? ""))
        {
            // Another request created the invoice between our check and our insert.
            if (transaction is not null) await transaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            logger.LogInformation("Final invoice for session {SessionId} was created by a concurrent request.", sessionId);
            return new(await GetAsync(sessionId, ct) ?? throw new InvalidOperationException("Final invoice conflict could not be resolved.", ex), false);
        }
        catch
        {
            // Nothing from a failed attempt may stay tracked and be saved by a later call.
            db.ChangeTracker.Clear();
            throw;
        }
    }
}
