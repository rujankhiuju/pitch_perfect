using System.Data;
using System.Data.Common;
using Ims.Modules.Identity;
using Ims.Shared.Audit;
using Ims.Shared.Contracts;
using Ims.Shared.Errors;
using Ims.Shared.Security;
using Ims.Shared.Time;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;

namespace Ims.Modules.Identity;

public sealed class AuthService
{
    private readonly DbContext _db;
    private readonly IPasswordHasher _hasher;
    private readonly IJwtTokenService _tokens;
    private readonly ITenantContextSetter _tenantSetter;
    private readonly IClock _clock;
    private readonly ICurrentUser _currentUser;
    private readonly StoreStateLoader _storeStateLoader;
    private readonly JwtOptions _jwtOptions;
    private readonly Lazy<Task<string>> _dummyHash;

    public AuthService(
        DbContext db,
        IPasswordHasher hasher,
        IJwtTokenService tokens,
        ITenantContextSetter tenantSetter,
        IClock clock,
        ICurrentUser currentUser,
        StoreStateLoader storeStateLoader,
        IOptions<JwtOptions> jwtOptions)
    {
        _db = db;
        _hasher = hasher;
        _tokens = tokens;
        _tenantSetter = tenantSetter;
        _clock = clock;
        _currentUser = currentUser;
        _storeStateLoader = storeStateLoader;
        _jwtOptions = jwtOptions.Value;
        _dummyHash = new Lazy<Task<string>>(() => _hasher.HashAsync("ims-dummy-password-for-timing"));
    }

    public async Task<LoginResponse> LoginAsync(LoginRequest request, string? ipAddress, CancellationToken cancellationToken = default)
    {
        var slug = (request.OrganizationSlug ?? string.Empty).Trim().ToLowerInvariant();
        var email = (request.Email ?? string.Empty).Trim().ToLowerInvariant();
        if (slug.Length == 0 || email.Length == 0 || string.IsNullOrEmpty(request.Password))
            throw InvalidCredentials();

        var lookup = await LookupAsync(slug, email, cancellationToken);
        if (lookup is null || !lookup.IsActive)
        {
            // Equalize timing for unknown users and inactive accounts.
            await _hasher.VerifyAsync(await _dummyHash.Value, request.Password ?? string.Empty, cancellationToken);
            throw InvalidCredentials();
        }

        var verified = await _hasher.VerifyAsync(lookup.PasswordHash, request.Password!, cancellationToken);
        if (!verified) throw InvalidCredentials();

        var refresh = _tokens.CreateRefreshToken(lookup.OrgId);
        var now = _clock.UtcNow;

        var ownedTransaction = _db.Database.CurrentTransaction is null
            ? await _db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        try
        {
            if (ownedTransaction is not null)
                await _tenantSetter.SetTenantAsync(lookup.OrgId, null, cancellationToken);

            var user = await _db.Set<User>().Include(u => u.Role).SingleAsync(u => u.Id == lookup.UserId, cancellationToken);
            if (!user.IsActive) throw InvalidCredentials();
            var tokenUser = ToTokenUser(user);
            var access = _tokens.CreateAccessToken(tokenUser);
            user.LastLoginAt = now;
            user.UpdatedAt = now;
            _db.Set<RefreshToken>().Add(new RefreshToken
            {
                OrgId = lookup.OrgId,
                UserId = lookup.UserId,
                FamilyId = Guid.NewGuid(),
                TokenHash = _tokens.HashRefreshToken(refresh),
                ExpiresAt = now.AddDays(_jwtOptions.RefreshTokenDays),
                CreatedAt = now,
                CreatedByIp = ipAddress
            });
            await _db.SaveChangesAsync(cancellationToken);
            var state = await _storeStateLoader.LoadAsync(lookup.OrgId, cancellationToken);
            if (ownedTransaction is not null) await ownedTransaction.CommitAsync(cancellationToken);
            return BuildLoginResponse(access, refresh, tokenUser, state);
        }
        finally
        {
            if (ownedTransaction is not null) await ownedTransaction.DisposeAsync();
        }
    }

    public async Task<LoginResponse> RefreshAsync(string refreshToken, string? ipAddress, CancellationToken cancellationToken = default)
    {
        if (!_tokens.TryParseOrgIdFromRefreshToken(refreshToken, out var orgId))
            throw new DomainException(ErrorCodes.InvalidRefreshToken, "Refresh token is invalid or expired.", 401);
        var hash = _tokens.HashRefreshToken(refreshToken);
        var now = _clock.UtcNow;

        var ownedTransaction = _db.Database.CurrentTransaction is null
            ? await _db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        if (ownedTransaction is null)
        {
            // Auth endpoints normally own their transaction; if a transaction is already open, tenant context is already applied.
        }
        else
        {
            await _tenantSetter.SetTenantAsync(orgId, null, cancellationToken);
        }

        try
        {
            var token = await _db.Set<RefreshToken>().SingleOrDefaultAsync(t => t.TokenHash == hash && t.OrgId == orgId, cancellationToken);
            if (token is null)
            {
                await RollbackQuietlyAsync(ownedTransaction);
                throw new DomainException(ErrorCodes.InvalidRefreshToken, "Refresh token is invalid or expired.", 401);
            }

            if (token.ReusedAt is not null || token.ReplacedByTokenId is not null)
            {
                // Reuse detection: revoke the entire token family and persist the revocation before failing the request.
                await RevokeFamilyAsync(token, now, markReused: true, cancellationToken);
                await _db.SaveChangesAsync(cancellationToken);
                if (ownedTransaction is not null) await ownedTransaction.CommitAsync(cancellationToken);
                throw new DomainException(ErrorCodes.RefreshTokenReused, "Refresh token reuse detected. All sessions in this family have been revoked.", 401);
            }

            if (token.RevokedAt is not null || token.ExpiresAt <= now)
            {
                await RollbackQuietlyAsync(ownedTransaction);
                throw new DomainException(ErrorCodes.InvalidRefreshToken, "Refresh token is invalid or expired.", 401);
            }

            var user = await _db.Set<User>().Include(u => u.Role).SingleOrDefaultAsync(u => u.Id == token.UserId && u.OrgId == orgId, cancellationToken);
            if (user is null || !user.IsActive)
            {
                await RollbackQuietlyAsync(ownedTransaction);
                throw new DomainException(ErrorCodes.InvalidRefreshToken, "Refresh token is invalid or expired.", 401);
            }

            var tokenUser = ToTokenUser(user);
            var access = _tokens.CreateAccessToken(tokenUser);
            var newRefresh = _tokens.CreateRefreshToken(orgId);
            var newToken = new RefreshToken
            {
                OrgId = orgId,
                UserId = user.Id,
                FamilyId = token.FamilyId,
                TokenHash = _tokens.HashRefreshToken(newRefresh),
                ExpiresAt = now.AddDays(_jwtOptions.RefreshTokenDays),
                CreatedAt = now,
                CreatedByIp = ipAddress
            };
            token.RevokedAt = now;
            token.ReplacedByTokenId = newToken.Id;
            _db.Set<RefreshToken>().Add(newToken);
            await _db.SaveChangesAsync(cancellationToken);
            var state = await _storeStateLoader.LoadAsync(orgId, cancellationToken);
            if (ownedTransaction is not null) await ownedTransaction.CommitAsync(cancellationToken);
            return BuildLoginResponse(access, newRefresh, tokenUser, state);
        }
        finally
        {
            if (ownedTransaction is not null) await ownedTransaction.DisposeAsync();
        }
    }

    public async Task LogoutAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        if (!_tokens.TryParseOrgIdFromRefreshToken(refreshToken, out var orgId)) return;
        var hash = _tokens.HashRefreshToken(refreshToken);
        var now = _clock.UtcNow;

        var ownedTransaction = _db.Database.CurrentTransaction is null
            ? await _db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        if (ownedTransaction is not null)
            await _tenantSetter.SetTenantAsync(orgId, null, cancellationToken);
        try
        {
            var token = await _db.Set<RefreshToken>().SingleOrDefaultAsync(t => t.TokenHash == hash && t.OrgId == orgId, cancellationToken);
            if (token is not null && token.RevokedAt is null)
            {
                token.RevokedAt = now;
                await _db.SaveChangesAsync(cancellationToken);
            }
            if (ownedTransaction is not null) await ownedTransaction.CommitAsync(cancellationToken);
        }
        finally
        {
            if (ownedTransaction is not null) await ownedTransaction.DisposeAsync();
        }
    }

    public async Task<MeResponse> MeAsync(CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated || _currentUser.OrgId is null || _currentUser.UserId is null)
            throw new DomainException(ErrorCodes.Unauthenticated, "Authentication is required.", 401);

        var user = await _db.Set<User>().Include(u => u.Role).SingleOrDefaultAsync(u => u.Id == _currentUser.UserId.Value, cancellationToken)
                   ?? throw new DomainException(ErrorCodes.Unauthenticated, "User no longer exists.", 401);
        var state = await _storeStateLoader.LoadAsync(user.OrgId, cancellationToken);
        return new MeResponse(ToAuthUser(user), !state.Organization.SetupComplete, state.Dto);
    }

    public async Task<ReauthResponse> VerifyPinAsync(string pin, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated || _currentUser.UserId is null || _currentUser.OrgId is null)
            throw new DomainException(ErrorCodes.Unauthenticated, "Authentication is required.", 401);
        if (string.IsNullOrWhiteSpace(pin) || pin.Length < 4 || pin.Length > 12)
            throw new DomainException(ErrorCodes.InvalidPin, "Manager PIN is invalid.", 403);

        var user = await _db.Set<User>().Include(u => u.Role).SingleOrDefaultAsync(u => u.Id == _currentUser.UserId.Value, cancellationToken);
        if (user is null || string.IsNullOrEmpty(user.PinHash))
            throw new DomainException(ErrorCodes.InvalidPin, "Manager PIN is not configured for this user.", 403);

        var ok = await _hasher.VerifyAsync(user.PinHash, pin, cancellationToken);
        if (!ok)
            throw new DomainException(ErrorCodes.InvalidPin, "Manager PIN is invalid.", 403);

        var tokenUser = ToTokenUser(user, _currentUser.BranchId ?? user.BranchId);
        var token = _tokens.CreateReauthToken(tokenUser, _currentUser.DeviceId);
        return new ReauthResponse(token.Token, token.ExpiresInSeconds);
    }

    private async Task RevokeFamilyAsync(RefreshToken reused, DateTimeOffset now, bool markReused, CancellationToken cancellationToken)
    {
        var family = await _db.Set<RefreshToken>()
            .Where(t => t.OrgId == reused.OrgId && t.FamilyId == reused.FamilyId && t.RevokedAt == null)
            .ToListAsync(cancellationToken);
        foreach (var token in family)
        {
            token.RevokedAt = now;
        }
        if (markReused) reused.ReusedAt = now;
    }

    private async Task RollbackQuietlyAsync(IDbContextTransaction? transaction)
    {
        if (transaction is not null) await transaction.RollbackAsync();
    }

    private static TokenUser ToTokenUser(User user, Guid? branchOverride = null)
    {
        if (user.Role is null)
            throw new InvalidOperationException("User role was not loaded.");
        return new TokenUser(
            user.Id,
            user.OrgId,
            branchOverride ?? user.BranchId,
            user.Email,
            user.FullName,
            user.Role.Name,
            user.Role.Permissions);
    }

    private LoginResponse BuildLoginResponse(AccessTokenResult access, string refresh, TokenUser user, LoadedStoreState state)
    {
        var permissions = user.Permissions ?? Permissions.ForRole(user.Role);
        return new LoginResponse(
            access.Token,
            refresh,
            access.ExpiresInSeconds,
            new AuthUserDto(user.UserId, user.OrgId, user.BranchId, user.Email, user.FullName, user.Role, permissions.ToList()),
            !state.Organization.SetupComplete,
            state.Dto);
    }

    private static AuthUserDto ToAuthUser(User user)
    {
        if (user.Role is null)
            throw new InvalidOperationException("User role was not loaded.");
        return new AuthUserDto(user.Id, user.OrgId, user.BranchId, user.Email, user.FullName, user.Role.Name, user.Role.Permissions.ToList());
    }

    private static DomainException InvalidCredentials() =>
        new(ErrorCodes.InvalidCredentials, "Organization, email or password is incorrect.", 401);

    private async Task<AuthLookup?> LookupAsync(string slug, string email, CancellationToken cancellationToken)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose) await connection.OpenAsync(cancellationToken);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT user_id, org_id, branch_id, email, full_name, role, password_hash, is_active, setup_complete FROM identity.authenticate_lookup(@slug, @email)";
            AddParameter(command, "slug", slug);
            AddParameter(command, "email", email);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return null;
            return new AuthLookup(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.IsDBNull(2) ? null : reader.GetGuid(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetString(6),
                reader.GetBoolean(7),
                reader.GetBoolean(8));
        }
        finally
        {
            if (shouldClose) await connection.CloseAsync();
        }
    }

    private static void AddParameter(DbCommand command, string name, object value)
    {
        var p = command.CreateParameter();
        p.ParameterName = name;
        p.Value = value;
        command.Parameters.Add(p);
    }

    private sealed record AuthLookup(
        Guid UserId,
        Guid OrgId,
        Guid? BranchId,
        string Email,
        string FullName,
        string Role,
        string PasswordHash,
        bool IsActive,
        bool SetupComplete);
}
