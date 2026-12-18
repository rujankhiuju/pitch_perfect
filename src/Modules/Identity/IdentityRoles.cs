using Ims.Shared.Security;

namespace Ims.Modules.Identity;

/// <summary>System role definitions seeded for a new organization.</summary>
public static class IdentityRoles
{
    public static IReadOnlyList<Role> CreateDefaultRoles(Guid orgId) => new[]
    {
        Create(orgId, Permissions.RoleAdmin),
        Create(orgId, Permissions.RoleManager),
        Create(orgId, Permissions.RoleCashier)
    };

    public static Role Create(Guid orgId, string name) => new()
    {
        Id = Guid.NewGuid(),
        OrgId = orgId,
        Name = name,
        Permissions = Permissions.ForRole(name).ToArray()
    };
}
