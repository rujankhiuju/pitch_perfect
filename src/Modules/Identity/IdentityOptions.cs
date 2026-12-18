namespace Ims.Modules.Identity;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    public string Issuer { get; set; } = "ims-api";
    public string Audience { get; set; } = "ims-web";
    public string SigningKey { get; set; } = string.Empty;
    public int AccessTokenMinutes { get; set; } = 15;
    public int RefreshTokenDays { get; set; } = 30;
    public int ReauthTokenMinutes { get; set; } = 5;
}

/// <summary>Argon2id parameters (documented in docs/decisions.md): m=64 MiB, t=3, p=1, 16-byte salt, 32-byte hash.</summary>
public sealed class Argon2Options
{
    public int MemorySizeKib { get; set; } = 65536;
    public int Iterations { get; set; } = 3;
    public int Parallelism { get; set; } = 1;
    public int HashSize { get; set; } = 32;
    public int SaltSize { get; set; } = 16;
}

public static class IdentityClaimTypes
{
    public const string OrgId = "org_id";
    public const string BranchId = "branch_id";
    public const string TokenType = "token_type";
    public const string TokenTypeAccess = "access";
    public const string TokenTypeReauth = "reauth";
    public const string Permission = "perm";
    public const string Role = "role";
    public const string DeviceId = "device_id";
    public const string FullName = "name";
}
