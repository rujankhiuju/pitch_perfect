namespace Ims.Shared.Contracts;

public sealed record CatalogProductChange(
    Guid Id,
    string Sku,
    string Name,
    string? Barcode,
    Guid? CategoryId,
    string UnitName,
    decimal SalePrice,
    decimal PurchasePrice,
    decimal VatRate,
    bool IsActive,
    bool TrackStock,
    bool IsDeleted,
    DateTimeOffset UpdatedAt);

public sealed record CatalogCategoryChange(
    Guid Id,
    string Name,
    bool IsDeleted,
    DateTimeOffset UpdatedAt);

public sealed record CatalogSyncBatch(
    IReadOnlyList<CatalogProductChange> Products,
    IReadOnlyList<CatalogCategoryChange> Categories,
    string? NextCursor,
    bool HasMore);

public interface ICatalogSyncSource
{
    Task<CatalogSyncBatch> GetChangesAsync(DateTimeOffset sinceUtc, string? cursor, int limit, CancellationToken cancellationToken = default);
}
