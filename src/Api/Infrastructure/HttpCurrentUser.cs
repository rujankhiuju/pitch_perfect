using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Ims.Shared.Security;
using Ims.Modules.Identity;

namespace Ims.Api.Infrastructure;

public sealed class HttpCurrentUser : ICurrentUser
{
    private readonly IHttpContextAccessor _accessor;

    public HttpCurrentUser(IHttpContextAccessor accessor) => _accessor = accessor;

    private ClaimsPrincipal? Principal => _accessor.HttpContext?.User;

    public bool IsAuthenticated => Principal?.Identity?.IsAuthenticated == true;

    public Guid? UserId => ParseGuid(Claim(JwtRegisteredClaimNames.Sub));
    public Guid? OrgId => ParseGuid(Claim(IdentityClaimTypes.OrgId));
    public Guid? BranchId => ParseGuid(Claim(IdentityClaimTypes.BranchId));
    public Guid? DeviceId
    {
        get
        {
            var fromClaim = ParseGuid(Claim(IdentityClaimTypes.DeviceId));
            if (fromClaim.HasValue) return fromClaim;
            var header = _accessor.HttpContext?.Request.Headers["X-Device-Id"].ToString();
            return ParseGuid(header);
        }
    }
    public string? Email => Principal?.FindFirstValue(JwtRegisteredClaimNames.Email) ?? Principal?.FindFirstValue(ClaimTypes.Email);
    public string? FullName => Principal?.FindFirstValue(IdentityClaimTypes.FullName) ?? Principal?.FindFirstValue(ClaimTypes.Name);
    public IReadOnlySet<string> Permissions =>
        Principal?.FindAll(IdentityClaimTypes.Permission).Select(c => c.Value).ToHashSet(StringComparer.Ordinal) ?? new HashSet<string>();
    public string? IpAddress => _accessor.HttpContext?.Connection.RemoteIpAddress?.ToString();
    public string? UserAgent
    {
        get
        {
            var ua = _accessor.HttpContext?.Request.Headers.UserAgent.ToString();
            return string.IsNullOrWhiteSpace(ua) ? null : (ua.Length > 500 ? ua[..500] : ua);
        }
    }

    public bool HasPermission(string permission) => Permissions.Contains(permission);

    private string? Claim(string type) => Principal?.FindFirstValue(type);

    private static Guid? ParseGuid(string? value) =>
        Guid.TryParse(value, out var guid) ? guid : null;
}
