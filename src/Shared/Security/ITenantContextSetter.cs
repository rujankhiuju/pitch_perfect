namespace Ims.Shared.Security;

/// <summary>
/// Applies the tenant to the current database transaction using set_config(..., true).
/// The setter never issues a session-level SET, so pooled connections cannot leak tenant context.
/// </summary>
public interface ITenantContextSetter
{
    Task SetTenantAsync(Guid orgId, Guid? branchId, CancellationToken cancellationToken = default);
}
