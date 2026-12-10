using GamingCafe.Api.Data;
using GamingCafe.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Tests;

public class FirstAdminProvisionerTests
{
    private static GamingCafeDbContext CreateDb() => new(new DbContextOptionsBuilder<GamingCafeDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    [Fact]
    public async Task UnauthorizedOperatorCannotProvision()
    {
        await using var db = CreateDb();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => FirstAdminProvisioner.ProvisionAsync(db, false, "operator", "long test password"));
        Assert.Empty(db.Users);
    }

    [Fact]
    public async Task AuthorizedFirstSetupCreatesHashedAdministratorAndClosesSetup()
    {
        await using var db = CreateDb();
        await FirstAdminProvisioner.ProvisionAsync(db, true, "operator", "long test password");
        var user = await db.Users.Include(u => u.UserRoles).SingleAsync();
        Assert.True(BCrypt.Net.BCrypt.Verify("long test password", user.PasswordHash));
        Assert.Single(user.UserRoles);
        Assert.Equal("SUPER_ADMIN", (await db.Roles.SingleAsync()).Code);
        await Assert.ThrowsAsync<InvalidOperationException>(() => FirstAdminProvisioner.ProvisionAsync(db, true, "another", "another long password"));
        Assert.Single(db.Users);
    }

    [Fact]
    public async Task MarkerPreventsSetupEvenIfUsersWereRemoved()
    {
        await using var db = CreateDb();
        await FirstAdminProvisioner.ProvisionAsync(db, true, "operator", "long test password");
        db.Users.RemoveRange(db.Users);
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => FirstAdminProvisioner.ProvisionAsync(db, true, "another", "another long password"));
    }
}
