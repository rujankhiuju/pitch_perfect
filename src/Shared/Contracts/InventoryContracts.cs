namespace Ims.Shared.Contracts;

/// <summary>Signed quantity movement: positive = stock in, negative = stock out.</summary>
public sealed record StockMovementRequest(
    Guid ProductId,
    Guid? WarehouseId,
    decimal Quantity,
    decimal UnitCost,
    string ReferenceType,
    Guid? ReferenceId,
    string? ReferenceNumber,
    DateTimeOffset OccurredAtUtc,
    string? Notes = null);

public sealed record StockMovementResult(
    Guid ProductId,
    Guid WarehouseId,
    decimal BalanceBefore,
    decimal BalanceAfter,
    bool Oversell);

public interface IDefaultWarehouseProvisioner
{
    Task<Guid> EnsureDefaultAsync(Guid branchId, string name, bool allowNegative = false, CancellationToken cancellationToken = default);
    Task<Guid?> GetDefaultWarehouseIdAsync(Guid? branchId, CancellationToken cancellationToken = default);
    /// <summary>Tenant-explicit lookup used during login before an authenticated principal exists.</summary>
    Task<Guid?> GetDefaultWarehouseIdForOrgAsync(Guid orgId, Guid? branchId, CancellationToken cancellationToken = default);
}

public interface IStockService
{
    /// <summary>
    /// Locks stock_balances rows (SELECT ... FOR UPDATE) in deterministic product/warehouse order,
    /// writes stock_ledger entries, and updates balances inside the caller's transaction.
    /// When allowNegativeStock is true, issues are always posted and oversell is reported; otherwise an
    /// insufficient balance rejects the whole batch with a domain error.
    /// </summary>
    Task<IReadOnlyList<StockMovementResult>> ApplyMovementsAsync(
        IReadOnlyList<StockMovementRequest> movements,
        bool allowNegativeStock,
        CancellationToken cancellationToken = default);

    Task<Guid?> GetDefaultWarehouseIdAsync(Guid? branchId, CancellationToken cancellationToken = default);
}
