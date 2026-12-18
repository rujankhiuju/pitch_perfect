using Ims.Shared.Primitives;

namespace Ims.Modules.Purchase;

public sealed class Supplier : TenantEntity, IHasTimestamps
{
    public string Name { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? Address { get; set; }
    public string? Pan { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Posted purchase bill. UPDATE and DELETE are blocked by a database trigger.</summary>
public sealed class PurchaseBill : BranchEntity, IHasTimestamps
{
    public Guid? SupplierId { get; set; }
    public string? SupplierInvoiceNumber { get; set; }
    public string Series { get; set; } = string.Empty;
    public string FiscalYear { get; set; } = string.Empty;
    public string DocumentNumber { get; set; } = string.Empty;
    public long Sequence { get; set; }
    public Guid WarehouseId { get; set; }
    public DateTimeOffset OccurredAtUtc { get; set; }
    public DateTimeOffset PostedAtUtc { get; set; }
    public string BsDate { get; set; } = string.Empty;
    public string Status { get; set; } = "posted";
    public decimal TaxableAmount { get; set; }
    public decimal VatAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public decimal PaidAmount { get; set; }
    public string? Notes { get; set; }
    public Guid? CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class PurchaseBillLine : BranchEntity
{
    public Guid BillId { get; set; }
    public int LineNumber { get; set; }
    public Guid ProductId { get; set; }
    public string Description { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public decimal UnitCost { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal VatRate { get; set; }
    public decimal TaxableAmount { get; set; }
    public decimal VatAmount { get; set; }
    public decimal LineTotal { get; set; }
}

public sealed class PurchaseBillPayment : BranchEntity
{
    public Guid BillId { get; set; }
    public int Sequence { get; set; }
    public string Method { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string? Reference { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
