using Ims.Api.Data;
using Ims.Shared.Security;

namespace Ims.Api.Infrastructure;

/// <summary>
/// Opens one transaction per authenticated tenant request and applies the transaction-local tenant setting.
/// Login/refresh/logout manage their own transactions, and sync push manages one transaction per offline item.
/// </summary>
public sealed class TenantTransactionMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<TenantTransactionMiddleware> _logger;

    public TenantTransactionMiddleware(RequestDelegate next, ILogger<TenantTransactionMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context, AppDbContext db, ICurrentUser currentUser, TenantContext tenant, ITenantContextSetter tenantSetter)
    {
        var path = context.Request.Path;
        var skip = path.Equals("/api/v1/sync/push", StringComparison.OrdinalIgnoreCase)
                   || path.Equals("/api/v1/auth/login", StringComparison.OrdinalIgnoreCase)
                   || path.Equals("/api/v1/auth/refresh", StringComparison.OrdinalIgnoreCase)
                   || path.Equals("/api/v1/auth/logout", StringComparison.OrdinalIgnoreCase)
                   || path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase)
                   || path.StartsWithSegments("/openapi", StringComparison.OrdinalIgnoreCase);

        if (skip || !currentUser.IsAuthenticated || tenant.OrgId is null)
        {
            await _next(context);
            return;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(context.RequestAborted);
        try
        {
            await tenantSetter.SetTenantAsync(tenant.OrgId.Value, tenant.BranchId, context.RequestAborted);
            await _next(context);
            await transaction.CommitAsync(context.RequestAborted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            try { await transaction.RollbackAsync(CancellationToken.None); }
            catch (Exception rollbackEx) { _logger.LogWarning(rollbackEx, "Failed to roll back tenant request transaction."); }
            throw;
        }
    }
}
