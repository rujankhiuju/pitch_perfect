using Ims.Api.Data;
using Ims.Shared.Errors;
using Ims.Shared.Security;
using Ims.Shared.Time;
using Ims.Modules.Sync;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Ims.Api.Infrastructure;

public sealed record CbmsCredentialInput(string EndpointUrl, string Username, string? Password, bool IsEnabled);

public sealed record CbmsCredentialStatusDto(Guid? Id, string EndpointUrl, string Username, bool IsEnabled, bool HasPassword, DateTimeOffset? UpdatedAt);

public sealed class CbmsCredentialService
{
    private readonly AppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly IDataProtector _protector;

    public CbmsCredentialService(AppDbContext db, ICurrentUser currentUser, IClock clock, IDataProtectionProvider provider)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _protector = provider.CreateProtector("ims.cbms.credentials.v1");
    }

    public async Task<CbmsCredentialStatusDto> GetAsync(CancellationToken cancellationToken = default)
    {
        RequireAdmin();
        var credential = await _db.CbmsCredentials.AsNoTracking().SingleOrDefaultAsync(c => c.OrgId == _currentUser.OrgId, cancellationToken);
        if (credential is null) return new CbmsCredentialStatusDto(null, string.Empty, string.Empty, false, false, null);
        return new CbmsCredentialStatusDto(credential.Id, credential.EndpointUrl, credential.Username, credential.IsEnabled,
            !string.IsNullOrEmpty(credential.PasswordEncrypted), credential.UpdatedAt);
    }

    public async Task<CbmsCredentialStatusDto> UpsertAsync(CbmsCredentialInput input, CancellationToken cancellationToken = default)
    {
        RequireAdmin();
        if (input is null) throw DomainException.Validation("CBMS credential body is required.");
        var endpoint = (input.EndpointUrl ?? string.Empty).Trim();
        if (endpoint.Length is < 1 or > 500 || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw DomainException.Validation("Endpoint URL must be a valid http(s) URL (max 500 characters).");
        var username = (input.Username ?? string.Empty).Trim();
        if (username.Length is < 1 or > 200) throw DomainException.Validation("Username must be 1-200 characters.");
        var password = input.Password;
        if (password is { Length: > 500 }) throw DomainException.Validation("Password must be at most 500 characters.");

        var orgId = _currentUser.OrgId!.Value;
        var credential = await _db.CbmsCredentials.SingleOrDefaultAsync(c => c.OrgId == orgId, cancellationToken);
        var now = _clock.UtcNow;
        if (credential is null)
        {
            if (string.IsNullOrEmpty(password)) throw DomainException.Validation("Password is required when configuring CBMS credentials.");
            credential = new CbmsCredential { OrgId = orgId, CreatedAt = now };
            _db.CbmsCredentials.Add(credential);
        }
        if (!string.IsNullOrEmpty(password))
            credential.PasswordEncrypted = _protector.Protect(password);
        credential.EndpointUrl = endpoint;
        credential.Username = username;
        credential.IsEnabled = input.IsEnabled;
        credential.UpdatedAt = now;
        await _db.SaveChangesAsync(cancellationToken);
        return new CbmsCredentialStatusDto(credential.Id, credential.EndpointUrl, credential.Username, credential.IsEnabled, true, credential.UpdatedAt);
    }

    private void RequireAdmin()
    {
        if (!_currentUser.IsAuthenticated) throw new DomainException(ErrorCodes.Unauthenticated, "Authentication is required.", 401);
        if (!_currentUser.HasPermission(Permissions.AdminManage)) throw DomainException.Forbidden();
    }
}
