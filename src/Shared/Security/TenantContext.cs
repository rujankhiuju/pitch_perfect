namespace Ims.Shared.Security;

/// <summary>
/// Resolved tenant scope for the current request or operation. The HTTP host populates this from
/// validated JWT claims (tests/development hosts may provide a stub implementation).
/// </summary>
public sealed record TenantContext(Guid? OrgId, Guid? BranchId, Guid? UserId);
