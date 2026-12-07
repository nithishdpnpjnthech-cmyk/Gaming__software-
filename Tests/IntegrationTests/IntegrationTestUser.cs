using GamingCafe.Api.Data;
using GamingCafe.Api.Models;

namespace GamingCafe.IntegrationTests;

internal static class IntegrationTestUser
{
    public static async Task<User> CreateAsync(GamingCafeDbContext db, CancellationToken ct = default)
    {
        var user = new User
        {
            Username = $"integration-{Guid.NewGuid():N}",
            PasswordHash = "test-token-only"
        };
        db.Users.Add(user);
        await db.SaveChangesAsync(ct);
        return user;
    }
}
