namespace Ims.Shared.Contracts;

public sealed record WarehouseChange(
    Guid Id,
    Guid BranchId,
    string Name,
    bool IsDefault,
    bool IsActive,
    bool IsDeleted,
    DateTimeOffset UpdatedAt);

public sealed record WarehouseSyncBatch(IReadOnlyList<WarehouseChange> Warehouses, string? NextCursor, bool HasMore);

public interface IInventorySyncSource
{
    Task<WarehouseSyncBatch> GetWarehouseChangesAsync(string? cursor, int limit, CancellationToken cancellationToken = default);
}
