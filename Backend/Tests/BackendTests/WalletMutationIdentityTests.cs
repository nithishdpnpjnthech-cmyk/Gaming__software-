using FluentAssertions;
using GamingCafe.Api.Services;

namespace GamingCafe.Api.Tests;

public sealed class WalletMutationIdentityTests
{
    [Fact]
    public void ReplayAcceptsOnlyTheSameFinancialEffect()
    {
        var requested = new WalletMutationIdentity(Guid.NewGuid(), -125.50m, "DEBIT", "WALLET", "INVOICE", Guid.NewGuid());

        Action exactReplay = () => WalletMutationIdentity.EnsureSame(requested, requested with { });
        exactReplay.Should().NotThrow();

        var conflicts = new[]
        {
            requested with { CustomerId = Guid.NewGuid() },
            requested with { Amount = -125.49m },
            requested with { TransactionType = "TOPUP" },
            requested with { PaymentMethod = "CASH" },
            requested with { ReferenceType = "POS" },
            requested with { ReferenceId = Guid.NewGuid() },
            requested with { ReferenceId = null }
        };
        foreach (var conflict in conflicts)
        {
            Action replay = () => WalletMutationIdentity.EnsureSame(requested, conflict);
            replay.Should().Throw<InvalidOperationException>().WithMessage("*different wallet transaction*");
        }
    }
}
