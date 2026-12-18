using Ims.Shared.Contracts;

namespace Ims.Modules.Inventory;

public sealed record WarehouseDto(Guid Id, Guid BranchId, string Name, bool IsDefault, bool IsActive);

public sealed record StockBalanceDto(Guid ProductId, Guid WarehouseId, string WarehouseName, decimal Quantity, DateTimeOffset UpdatedAt);

public sealed record StockLedgerDto(
    Guid Id,
    Guid ProductId,
    Guid WarehouseId,
    string WarehouseName,
    decimal QuantityChange,
    decimal BalanceAfter,
    decimal UnitCost,
    string ReferenceType,
    Guid? ReferenceId,
    string? ReferenceNumber,
    string? Notes,
    DateTimeOffset OccurredAtUtc);

public sealed record StockAdjustmentLineRequest(Guid ProductId, decimal QuantityChange, decimal UnitCost);

public sealed record StockAdjustmentRequest(Guid? WarehouseId, string Reason, string? Notes, IReadOnlyList<StockAdjustmentLineRequest> Lines);

public sealed record StockAdjustmentResult(Guid AdjustmentId, Guid WarehouseId, IReadOnlyList<StockMovementResult> Movements);

public sealed record PagedStockLedgerDto(IReadOnlyList<StockLedgerDto> Items, int Page, int PageSize, int TotalCount, int TotalPages);
