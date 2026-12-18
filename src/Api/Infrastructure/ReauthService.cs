using System.IdentityModel.Tokens.Jwt;
using System.Text;
using Ims.Modules.Identity;
using Ims.Shared.Audit;
using Ims.Shared.Errors;
using Ims.Shared.Security;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Ims.Api.Infrastructure;

public interface IReauthService
{
    Task RequireAsync(string action, CancellationToken cancellationToken = default);
}

/// <summary>Validates the short-lived manager re-auth token issued by POST /api/v1/auth/verify-pin.</summary>
public sealed class ReauthService : IReauthService
{
    private readonly IHttpContextAccessor _http;
    private readonly ICurrentUser _currentUser;
    private readonly IAuditWriter _audit;
    private readonly JwtOptions _options;
    private readonly SymmetricSecurityKey _key;

    public ReauthService(
        IHttpContextAccessor http,
        ICurrentUser currentUser,
        IAuditWriter audit,
        IOptions<JwtOptions> options)
    {
        _http = http;
        _currentUser = currentUser;
        _audit = audit;
        _options = options.Value;
        _key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_options.SigningKey));
    }

    public Task RequireAsync(string action, CancellationToken cancellationToken = default)
    {
        var context = _http.HttpContext;
        var token = context?.Request.Headers["X-Reauth-Token"].ToString();
        if (string.IsNullOrWhiteSpace(token))
            throw new DomainException(ErrorCodes.ReauthRequired, "Manager re-authorization is required. Verify the manager PIN and retry.", 403);
        try
        {
            var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
            var parameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = _options.Issuer,
                ValidateAudience = true,
                ValidAudience = _options.Audience,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = _key,
                ClockSkew = TimeSpan.FromSeconds(30),
                NameClaimType = JwtRegisteredClaimNames.Sub,
                RoleClaimType = IdentityClaimTypes.Role
            };
            var principal = handler.ValidateToken(token, parameters, out _);
            var tokenType = principal.FindFirst(IdentityClaimTypes.TokenType)?.Value;
            var userId = principal.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
            var orgId = principal.FindFirst(IdentityClaimTypes.OrgId)?.Value;
            var branchId = principal.FindFirst(IdentityClaimTypes.BranchId)?.Value;
            if (tokenType != IdentityClaimTypes.TokenTypeReauth
                || !Guid.TryParse(userId, out var tokenUser)
                || tokenUser != _currentUser.UserId
                || !Guid.TryParse(orgId, out var tokenOrg)
                || tokenOrg != _currentUser.OrgId)
                throw new DomainException(ErrorCodes.ReauthRequired, "Manager re-authorization token is invalid.", 403);
            if (_currentUser.BranchId.HasValue && Guid.TryParse(branchId, out var tokenBranch) && tokenBranch != _currentUser.BranchId.Value)
                throw new DomainException(ErrorCodes.ReauthRequired, "Manager re-authorization token belongs to another branch.", 403);
        }
        catch (DomainException) { throw; }
        catch (Exception)
        {
            throw new DomainException(ErrorCodes.ReauthRequired, "Manager re-authorization token is invalid or expired.", 403);
        }

        _audit.Add("Reauth", _currentUser.UserId?.ToString("D") ?? string.Empty, "reauth." + action,
            before: null, after: new { action, authorized = true });
        return Task.CompletedTask;
    }
}
