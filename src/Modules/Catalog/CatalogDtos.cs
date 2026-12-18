using Ims.Shared.Contracts;

namespace Ims.Modules.Catalog;

public sealed record CategoryDto(Guid Id, string Name, DateTimeOffset UpdatedAt);

public sealed record ProductDto(
    Guid Id,
    string Sku,
    string Name,
    string? Barcode,
    Guid? CategoryId,
    string? CategoryName,
    string UnitName,
    decimal SalePrice,
    decimal PurchasePrice,
    decimal VatRate,
    bool IsActive,
    bool TrackStock,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record PagedProductsDto(IReadOnlyList<ProductDto> Items, int Page, int PageSize, int TotalCount, int TotalPages);
