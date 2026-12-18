using Ims.Shared.Primitives;

namespace Ims.Modules.Sales;

public static class DocumentSeriesKinds
{
    public const string Invoice = "INV";
    public const string CreditNote = "CN";
}

public static class OfflineBlockStatuses
{
    public const string Active = "active";
    public const string Expired = "expired";
    public const string Cancelled = "cancelled";
}

public sealed class DocSeries : IHasOrgId, IHasTimestamps
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrgId { get; set; }
    public Guid BranchId { get; set; }
    public string Series { get; set; } = string.Empty;
    public string FiscalYear { get; set; } = string.Empty;
    public long NextNumber { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class OfflineNumberBlock : IHasOrgId, IHasTimestamps
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrgId { get; set; }
    public Guid BranchId { get; set; }
    public string Series { get; set; } = string.Empty;
    public string FiscalYear { get; set; } = string.Empty;
    public long StartSequence { get; set; }
    public long EndSequence { get; set; }
    public Guid? DeviceId { get; set; }
    public Guid? UserId { get; set; }
    public string Status { get; set; } = OfflineBlockStatuses.Active;
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public DateTimeOffset? CancelledAtUtc { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class OfflineNumberCancellation : IHasOrgId
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrgId { get; set; }
    public Guid BranchId { get; set; }
    public Guid BlockId { get; set; }
    public string Series { get; set; } = string.Empty;
    public string FiscalYear { get; set; } = string.Empty;
    public long Sequence { get; set; }
    public string Number { get; set; } = string.Empty;
    public string Reason { get; set; } = "block_expired";
    public DateTimeOffset CancelledAtUtc { get; set; }
}

public sealed class InvoiceChainHead : IHasOrgId
{
    public Guid OrgId { get; set; }
    public Guid BranchId { get; set; }
    public string Series { get; set; } = string.Empty;
    public string FiscalYear { get; set; } = string.Empty;
    public string LastHash { get; set; } = string.Empty;
    public int LastChainSequence { get; set; }
    public Guid? LastInvoiceId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class Customer : TenantEntity, IHasTimestamps
{
    public string Name { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public decimal CreditLimit { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class Invoice : BranchEntity, IHasTimestamps
{
    public string Series { get; set; } = string.Empty;
    public string FiscalYear { get; set; } = string.Empty;
    public string DocumentNumber { get; set; } = string.Empty;
    public long Sequence { get; set; }
    public int ChainSequence { get; set; }
    public string Status { get; set; } = InvoiceStatuses.Posted;
    public string Source { get; set; } = "online";
    public Guid? CustomerId { get; set; }
    public Guid WarehouseId { get; set; }
    public Guid? CashierUserId { get; set; }
    public Guid? DeviceId { get; set; }
    public DateTimeOffset OccurredAtUtc { get; set; }
    public DateTimeOffset PostedAtUtc { get; set; }
    public string BsDate { get; set; } = string.Empty;
    public bool PricesVatInclusive { get; set; }
    public decimal TaxableAmount { get; set; }
    public decimal VatAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public decimal PaidAmount { get; set; }
    public decimal ChangeDue { get; set; }
    public string? Notes { get; set; }
    public bool FlaggedForReview { get; set; }
    public string[] ReviewReasons { get; set; } = Array.Empty<string>();
    public string PrevHash { get; set; } = string.Empty;
    public string InvoiceHash { get; set; } = string.Empty;
    public string StoreSnapshotJson { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public static class InvoiceStatuses
{
    public const string Posted = "posted";
}

public sealed class InvoiceLine : BranchEntity
{
    public Guid InvoiceId { get; set; }
    public int LineNumber { get; set; }
    public Guid? ProductId { get; set; }
    public string? Sku { get; set; }
    public string Description { get; set; } = string.Empty;
    public string? UnitName { get; set; }
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal VatRate { get; set; }
    public decimal GrossAmount { get; set; }
    public decimal TaxableAmount { get; set; }
    public decimal VatAmount { get; set; }
    public decimal LineTotal { get; set; }
}

public sealed class Payment : BranchEntity
{
    public Guid InvoiceId { get; set; }
    public int Sequence { get; set; }
    public string Method { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string? Reference { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class CreditNote : BranchEntity
{
    public Guid InvoiceId { get; set; }
    public string Series { get; set; } = string.Empty;
    public string FiscalYear { get; set; } = string.Empty;
    public string DocumentNumber { get; set; } = string.Empty;
    public long Sequence { get; set; }
    public string Status { get; set; } = InvoiceStatuses.Posted;
    public string Reason { get; set; } = string.Empty;
    public string? Source { get; set; }
    public Guid? CustomerId { get; set; }
    public Guid WarehouseId { get; set; }
    public Guid? CashierUserId { get; set; }
    public DateTimeOffset OccurredAtUtc { get; set; }
    public DateTimeOffset PostedAtUtc { get; set; }
    public string BsDate { get; set; } = string.Empty;
    public bool PricesVatInclusive { get; set; }
    public decimal TaxableAmount { get; set; }
    public decimal VatAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public bool Restock { get; set; }
    public bool FlaggedForReview { get; set; }
    public string[] ReviewReasons { get; set; } = Array.Empty<string>();
    public string StoreSnapshotJson { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class CreditNoteLine : BranchEntity
{
    public Guid CreditNoteId { get; set; }
    public Guid OriginalInvoiceLineId { get; set; }
    public Guid? ProductId { get; set; }
    public string Description { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal VatRate { get; set; }
    public decimal TaxableAmount { get; set; }
    public decimal VatAmount { get; set; }
    public decimal LineTotal { get; set; }
}
