using System.IdentityModel.Tokens.Jwt;
using Ims.Modules.Identity;
using Ims.Shared.Security;
using Ims.Shared.Time;
using Microsoft.Extensions.Options;

namespace Ims.UnitTests;

public sealed class IdentitySecurityTests
{
    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = now;
    }

    private static Argon2Options TestArgonOptions() => new()
    {
        MemorySizeKib = 4096,
        Iterations = 2,
        Parallelism = 1,
        HashSize = 32,
        SaltSize = 16
    };

    private static JwtOptions TestJwtOptions() => new()
    {
        Issuer = "ims-test",
        Audience = "ims-test-web",
        SigningKey = "unit-test-signing-key-with-at-least-32-bytes-entropy",
        AccessTokenMinutes = 15,
        RefreshTokenDays = 30,
        ReauthTokenMinutes = 5
    };

    [Fact]
    public async Task Argon2Id_HashUsesDocumentedParameters_AndVerifiesCorrectly()
    {
        var hasher = new Argon2PasswordHasher(Options.Create(TestArgonOptions()));
        var hash1 = await hasher.HashAsync("CorrectHorse!42");
        var hash2 = await hasher.HashAsync("CorrectHorse!42");
        Assert.StartsWith("$argon2id$v=19$m=4096,t=2,p=1$", hash1);
        Assert.NotEqual(hash1, hash2); // unique random salt
        Assert.True(await hasher.VerifyAsync(hash1, "CorrectHorse!42"));
        Assert.False(await hasher.VerifyAsync(hash1, "wrong"));
        Assert.False(await hasher.VerifyAsync("not-a-hash", "CorrectHorse!42"));
        Assert.False(await hasher.VerifyAsync("", ""));
        // Tampered parameters/hash fail closed.
        var tampered = hash1[..^4] + "AAAA";
        Assert.False(await hasher.VerifyAsync(tampered, "CorrectHorse!42"));
    }

    [Fact]
    public void JwtTokens_CarryTypeUserOrgBranchAndPermissions()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero));
        var service = new JwtTokenService(Options.Create(TestJwtOptions()), clock);
        var user = new TokenUser(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "cashier@example.com", "Cashier", Permissions.RoleCashier);
        var deviceId = Guid.NewGuid();

        var access = service.CreateAccessToken(user, deviceId);
        var reauth = service.CreateReauthToken(user, deviceId);
        var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
        var accessJwt = handler.ReadJwtToken(access.Token);
        var reauthJwt = handler.ReadJwtToken(reauth.Token);

        Assert.Equal(IdentityClaimTypes.TokenTypeAccess, accessJwt.Claims.Single(c => c.Type == IdentityClaimTypes.TokenType).Value);
        Assert.Equal(IdentityClaimTypes.TokenTypeReauth, reauthJwt.Claims.Single(c => c.Type == IdentityClaimTypes.TokenType).Value);
        Assert.Equal(user.UserId.ToString(), accessJwt.Subject);
        Assert.Contains(accessJwt.Claims, c => c.Type == IdentityClaimTypes.OrgId && c.Value == user.OrgId.ToString());
        Assert.Contains(accessJwt.Claims, c => c.Type == IdentityClaimTypes.BranchId && c.Value == user.BranchId.ToString());
        Assert.Contains(accessJwt.Claims, c => c.Type == IdentityClaimTypes.DeviceId && c.Value == deviceId.ToString());
        Assert.Contains(accessJwt.Claims, c => c.Type == IdentityClaimTypes.Permission && c.Value == Permissions.SalesSell);
        Assert.Equal(15 * 60, access.ExpiresInSeconds);
        Assert.Equal(5 * 60, reauth.ExpiresInSeconds);
        Assert.Equal(clock.UtcNow.AddMinutes(15), access.ExpiresAtUtc);
        Assert.Equal(clock.UtcNow.AddMinutes(5), reauth.ExpiresAtUtc);
        // Access and reauth tokens are not interchangeable.
        var reauthClaims = reauthJwt.Claims.Where(c => c.Type == IdentityClaimTypes.TokenType).Select(c => c.Value).ToList();
        Assert.DoesNotContain(IdentityClaimTypes.TokenTypeAccess, reauthClaims);
    }

    [Fact]
    public void JwtTokenService_RejectsShortSigningKey()
    {
        var options = TestJwtOptions();
        options.SigningKey = "too-short";
        Assert.Throws<InvalidOperationException>(() => new JwtTokenService(Options.Create(options), new FixedClock(DateTimeOffset.UtcNow)));
    }

    [Fact]
    public void RefreshTokens_AreOpaquePrefixedWithOrgId_AndHashedAsLowercaseSha256Hex()
    {
        var service = new JwtTokenService(Options.Create(TestJwtOptions()), new FixedClock(DateTimeOffset.UtcNow));
        var orgId = Guid.NewGuid();
        var token = service.CreateRefreshToken(orgId);
        Assert.StartsWith(orgId.ToString("N") + ".", token);
        Assert.True(service.TryParseOrgIdFromRefreshToken(token, out var parsed));
        Assert.Equal(orgId, parsed);
        Assert.False(service.TryParseOrgIdFromRefreshToken("garbage", out _));
        Assert.False(service.TryParseOrgIdFromRefreshToken(null, out _));

        var hash = service.HashRefreshToken(token);
        Assert.Matches("^[0-9a-f]{64}$", hash);
        Assert.Equal(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)).Length * 2, hash.Length);
        Assert.NotEqual(token, hash);
        Assert.NotEqual(token, service.CreateRefreshToken(orgId));
        // Token prefix is not leaked in the stored hash input: raw token alone is hashed.
        Assert.Equal(CanonicalSha(token), hash);
    }

    private static string CanonicalSha(string text) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    [Fact]
    public void RolePermissions_MatchExpectedRoleBoundaries()
    {
        Assert.Contains(Permissions.AdminManage, Permissions.ForRole(Permissions.RoleAdmin));
        Assert.Contains(Permissions.SalesSell, Permissions.ForRole(Permissions.RoleCashier));
        Assert.DoesNotContain(Permissions.AdminManage, Permissions.ForRole(Permissions.RoleCashier));
        Assert.DoesNotContain(Permissions.SalesVoid, Permissions.ForRole(Permissions.RoleCashier));
        Assert.Contains(Permissions.SalesVoid, Permissions.ForRole(Permissions.RoleManager));
        Assert.Contains(Permissions.InventoryAdjust, Permissions.ForRole(Permissions.RoleManager));
        Assert.DoesNotContain(Permissions.AdminManage, Permissions.ForRole(Permissions.RoleManager));
        Assert.Empty(Permissions.ForRole("unknown"));
    }
}
