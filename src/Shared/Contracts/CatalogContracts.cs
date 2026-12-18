namespace Ims.Shared.Contracts;

public sealed record ProductSnapshot(
    Guid Id,
    Guid OrgId,
    string Sku,
    string Name,
    string? Barcode,
    string UnitName,
    decimal SalePrice,
    decimal PurchasePrice,
    decimal VatRate,
    bool IsActive,
    bool TrackStock,
    bool IsDeleted);

public sealed record UpsertProductRequest(
    Guid? Id,
    string Sku,
    string Name,
    string? Barcode,
    Guid? CategoryId,
    string UnitName,
    decimal SalePrice,
    decimal PurchasePrice,
    decimal VatRate,
    bool IsActive,
    bool TrackStock);

public interface ICatalogLookup
{
    Task<IReadOnlyDictionary<Guid, ProductSnapshot>> GetProductsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default);
}
