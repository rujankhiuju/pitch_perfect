using Ims.Shared.Primitives;

namespace Ims.Modules.Catalog;

public sealed class Category : TenantEntity, IHasTimestamps, ISoftDeletable
{
    public string Name { get; set; } = string.Empty;
    public bool IsDeleted { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class Product : TenantEntity, IHasTimestamps, ISoftDeletable
{
    public string Sku { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Barcode { get; set; }
    public Guid? CategoryId { get; set; }
    public string UnitName { get; set; } = "pcs";
    public decimal SalePrice { get; set; }
    public decimal PurchasePrice { get; set; }
    public decimal VatRate { get; set; }
    public bool IsActive { get; set; } = true;
    public bool TrackStock { get; set; } = true;
    public bool IsDeleted { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
