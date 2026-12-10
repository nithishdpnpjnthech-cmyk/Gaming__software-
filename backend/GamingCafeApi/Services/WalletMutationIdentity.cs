namespace GamingCafe.Api.Services;

/// <summary>
/// Identifies the financial effect of a wallet request. A replay must not
/// silently substitute another payment instrument or business reference.
/// </summary>
internal sealed record WalletMutationIdentity(
    Guid CustomerId,
    decimal Amount,
    string TransactionType,
    string PaymentMethod,
    string? ReferenceType,
    Guid? ReferenceId)
{
    internal static void EnsureSame(WalletMutationIdentity requested, WalletMutationIdentity recorded)
    {
        if (requested != recorded)
            throw new InvalidOperationException("Idempotency key is already used for a different wallet transaction.");
    }
}
