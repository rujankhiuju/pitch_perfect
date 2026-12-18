using Ims.Shared.Primitives;

namespace Ims.Modules.Inventory;

public sealed class Warehouse : BranchEntity, IHasTimestamps, ISoftDeletable
{
    public string Name { get; set; } = string.Empty;
    public bool AllowNegative { get; set; }
    public bool IsDefault { get; set; }
    public bool IsActive { get; set; } = true;
    public bool IsDeleted { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class StockBalance : Entity, IHasOrgId, IHasBranchId, IHasTimestamps
{
    public Guid OrgId { get; set; }
    public Guid BranchId { get; set; }
    public Guid WarehouseId { get; set; }
    public Guid ProductId { get; set; }
    public decimal Quantity { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Append-only stock ledger. UPDATE and DELETE are blocked by a database trigger.</summary>
public sealed class StockLedger : Entity, IHasOrgId, IHasBranchId
{
    public Guid OrgId { get; set; }
    public Guid BranchId { get; set; }
    public Guid WarehouseId { get; set; }
    public Guid ProductId { get; set; }
    public decimal QuantityChange { get; set; }
    public decimal BalanceAfter { get; set; }
    public decimal UnitCost { get; set; }
    public string ReferenceType { get; set; } = string.Empty;
    public Guid? ReferenceId { get; set; }
    public string? ReferenceNumber { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset OccurredAtUtc { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class StockAdjustment : BranchEntity, IHasTimestamps
{
    public Guid WarehouseId { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string? Notes { get; set; }
    public DateTimeOffset AdjustedAtUtc { get; set; }
    public Guid? CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class StockAdjustmentLine : BranchEntity
{
    public Guid AdjustmentId { get; set; }
    public Guid ProductId { get; set; }
    public decimal QuantityChange { get; set; }
    public decimal UnitCost { get; set; }
}
