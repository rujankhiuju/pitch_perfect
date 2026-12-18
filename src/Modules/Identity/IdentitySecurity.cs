using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Ims.Modules.Identity;
using Ims.Shared.Security;
using Ims.Shared.Time;
using Konscious.Security.Cryptography;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Ims.Modules.Identity;

public interface IPasswordHasher
{
    Task<string> HashAsync(string secret, CancellationToken cancellationToken = default);
    Task<bool> VerifyAsync(string encodedHash, string secret, CancellationToken cancellationToken = default);
}

public sealed class Argon2PasswordHasher : IPasswordHasher
{
    private readonly Argon2Options _options;

    public Argon2PasswordHasher(IOptions<Argon2Options> options) => _options = options.Value;

    public async Task<string> HashAsync(string secret, CancellationToken cancellationToken = default)
    {
        var salt = RandomNumberGenerator.GetBytes(_options.SaltSize);
        var hash = await DeriveAsync(secret, salt, _options.MemorySizeKib, _options.Iterations, _options.Parallelism, _options.HashSize);
        return $"$argon2id$v=19$m={_options.MemorySizeKib},t={_options.Iterations},p={_options.Parallelism}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public async Task<bool> VerifyAsync(string encodedHash, string secret, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(encodedHash) || string.IsNullOrEmpty(secret)) return false;
        var parts = encodedHash.Split('$', StringSplitOptions.None);
        // ["", "argon2id", "v=19", "m=...,t=...,p=...", salt, hash]
        if (parts.Length != 6 || parts[1] != "argon2id") return false;

        var parameters = parts[3].Split(',');
        if (parameters.Length != 3) return false;
        if (!TryReadParameter(parameters[0], "m=", out var memory) ||
            !TryReadParameter(parameters[1], "t=", out var iterations) ||
            !TryReadParameter(parameters[2], "p=", out var parallelism))
            return false;
        if (memory <= 0 || iterations <= 0 || parallelism <= 0) return false;

        byte[] salt;
        byte[] expected;
        try
        {
            salt = Convert.FromBase64String(parts[4]);
            expected = Convert.FromBase64String(parts[5]);
        }
        catch (FormatException)
        {
            return false;
        }

        if (expected.Length == 0) return false;
        var actual = await DeriveAsync(secret, salt, memory, iterations, parallelism, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    private static bool TryReadParameter(string text, string prefix, out int value)
    {
        value = 0;
        return text.StartsWith(prefix, StringComparison.Ordinal) &&
               int.TryParse(text[prefix.Length..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out value);
    }

    private static async Task<byte[]> DeriveAsync(string secret, byte[] salt, int memoryKib, int iterations, int parallelism, int hashSize)
    {
        using var argon2 = new Argon2id(Encoding.UTF8.GetBytes(secret))
        {
            Salt = salt,
            DegreeOfParallelism = parallelism,
            MemorySize = memoryKib,
            Iterations = iterations
        };
        return await argon2.GetBytesAsync(hashSize);
    }
}

public sealed record TokenUser(
    Guid UserId,
    Guid OrgId,
    Guid? BranchId,
    string Email,
    string FullName,
    string Role,
    IReadOnlyList<string>? Permissions = null);

public sealed record AccessTokenResult(string Token, DateTimeOffset ExpiresAtUtc, int ExpiresInSeconds);

public interface IJwtTokenService
{
    AccessTokenResult CreateAccessToken(TokenUser user, Guid? deviceId = null);
    AccessTokenResult CreateReauthToken(TokenUser user, Guid? deviceId = null);
    string CreateRefreshToken(Guid orgId);
    string HashRefreshToken(string refreshToken);
    bool TryParseOrgIdFromRefreshToken(string? refreshToken, out Guid orgId);
}

public sealed class JwtTokenService : IJwtTokenService
{
    private readonly JwtOptions _options;
    private readonly IClock _clock;
    private readonly SymmetricSecurityKey _key;

    public JwtTokenService(IOptions<JwtOptions> options, IClock clock)
    {
        _options = options.Value;
        _clock = clock;
        if (string.IsNullOrWhiteSpace(_options.SigningKey) || Encoding.UTF8.GetByteCount(_options.SigningKey) < 32)
            throw new InvalidOperationException("Jwt:SigningKey must be configured with at least 32 bytes of entropy.");
        _key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_options.SigningKey));
    }

    public AccessTokenResult CreateAccessToken(TokenUser user, Guid? deviceId = null) =>
        CreateToken(user, IdentityClaimTypes.TokenTypeAccess, _options.AccessTokenMinutes, deviceId);

    public AccessTokenResult CreateReauthToken(TokenUser user, Guid? deviceId = null) =>
        CreateToken(user, IdentityClaimTypes.TokenTypeReauth, _options.ReauthTokenMinutes, deviceId);

    private AccessTokenResult CreateToken(TokenUser user, string tokenType, int minutes, Guid? deviceId)
    {
        var now = _clock.UtcNow;
        var expires = now.AddMinutes(minutes);
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.UserId.ToString()),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new(IdentityClaimTypes.OrgId, user.OrgId.ToString()),
            new(IdentityClaimTypes.TokenType, tokenType),
            new(IdentityClaimTypes.Role, user.Role),
            new(IdentityClaimTypes.FullName, user.FullName),
            new(JwtRegisteredClaimNames.Email, user.Email)
        };
        if (user.BranchId.HasValue) claims.Add(new Claim(IdentityClaimTypes.BranchId, user.BranchId.Value.ToString()));
        if (deviceId.HasValue) claims.Add(new Claim(IdentityClaimTypes.DeviceId, deviceId.Value.ToString()));
        foreach (var permission in user.Permissions ?? Permissions.ForRole(user.Role))
            claims.Add(new Claim(IdentityClaimTypes.Permission, permission));

        var token = new JwtSecurityToken(
            issuer: _options.Issuer,
            audience: _options.Audience,
            claims: claims,
            notBefore: now.UtcDateTime,
            expires: expires.UtcDateTime,
            signingCredentials: new SigningCredentials(_key, SecurityAlgorithms.HmacSha256));

        var encoded = new JwtSecurityTokenHandler().WriteToken(token);
        return new AccessTokenResult(encoded, expires, minutes * 60);
    }

    public string CreateRefreshToken(Guid orgId)
    {
        var random = RandomNumberGenerator.GetBytes(32);
        var raw = Convert.ToBase64String(random).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        // The org id prefix lets the refresh endpoint open the correct tenant transaction before hitting RLS.
        return $"{orgId:N}.{raw}";
    }

    public string HashRefreshToken(string refreshToken)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(refreshToken));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public bool TryParseOrgIdFromRefreshToken(string? refreshToken, out Guid orgId)
    {
        orgId = Guid.Empty;
        if (string.IsNullOrWhiteSpace(refreshToken)) return false;
        var dot = refreshToken.IndexOf('.');
        if (dot <= 0) return false;
        return Guid.TryParseExact(refreshToken[..dot], "N", out orgId);
    }
}
