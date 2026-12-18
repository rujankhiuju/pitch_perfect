using System.Text.RegularExpressions;
using Ims.Shared.Contracts;
using Ims.Shared.Errors;
using Ims.Shared.Money;
using Ims.Shared.Pagination;
using Ims.Shared.Security;
using Ims.Shared.Time;
using Microsoft.EntityFrameworkCore;

namespace Ims.Modules.Catalog;

public sealed partial class CatalogService : ICatalogLookup, ICatalogSyncSource
{
    private readonly DbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;

    public CatalogService(DbContext db, ICurrentUser currentUser, IClock clock)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
    }

    public async Task<PagedProductsDto> ListProductsAsync(
        string? search,
        Guid? categoryId,
        bool activeOnly,
        PageRequest page,
        CancellationToken cancellationToken = default)
    {
        RequirePermission(Permissions.CatalogRead);
        var query = _db.Set<Product>().AsNoTracking().Where(p => !p.IsDeleted);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(p => p.Name.ToLower().Contains(term) || p.Sku.ToLower().Contains(term) || (p.Barcode != null && p.Barcode.ToLower().Contains(term)));
        }
        if (categoryId.HasValue) query = query.Where(p => p.CategoryId == categoryId.Value);
        if (activeOnly) query = query.Where(p => p.IsActive);

        var total = await query.CountAsync(cancellationToken);
        query = ApplySort(query, page.Sort);
        var products = await query.Skip(page.Skip).Take(page.NormalizedPageSize).ToListAsync(cancellationToken);
        var categoryIds = products.Where(p => p.CategoryId.HasValue).Select(p => p.CategoryId!.Value).Distinct().ToList();
        var categories = categoryIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await _db.Set<Category>().AsNoTracking().Where(c => categoryIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);

        var items = products.Select(p => ToDto(p, p.CategoryId.HasValue && categories.TryGetValue(p.CategoryId.Value, out var n) ? n : null)).ToList();
        return new PagedProductsDto(items, page.NormalizedPage, page.NormalizedPageSize, total,
            (int)Math.Ceiling(total / (double)page.NormalizedPageSize));
    }

    public async Task<ProductDto> GetProductAsync(Guid id, CancellationToken cancellationToken = default)
    {
        RequirePermission(Permissions.CatalogRead);
        var product = await _db.Set<Product>().AsNoTracking().SingleOrDefaultAsync(p => p.Id == id && !p.IsDeleted, cancellationToken)
                      ?? throw DomainException.NotFound("Product", id);
        string? categoryName = null;
        if (product.CategoryId.HasValue)
            categoryName = await _db.Set<Category>().AsNoTracking().Where(c => c.Id == product.CategoryId.Value).Select(c => c.Name).FirstOrDefaultAsync(cancellationToken);
        return ToDto(product, categoryName);
    }

    public async Task<ProductDto> CreateProductAsync(UpsertProductRequest request, CancellationToken cancellationToken = default)
    {
        RequirePermission(Permissions.CatalogManage);
        ValidateProduct(request);
        var orgId = RequireOrgId();
        var sku = request.Sku.Trim().ToUpperInvariant();
        var barcode = NormalizeOptional(request.Barcode);
        await EnsureUniqueAsync(sku, barcode, null, cancellationToken);
        await EnsureCategoryExistsAsync(request.CategoryId, cancellationToken);

        var now = _clock.UtcNow;
        var product = new Product
        {
            OrgId = orgId,
            Sku = sku,
            Name = request.Name.Trim(),
            Barcode = barcode,
            CategoryId = request.CategoryId,
            UnitName = request.UnitName.Trim(),
            SalePrice = request.SalePrice,
            PurchasePrice = request.PurchasePrice,
            VatRate = request.VatRate,
            IsActive = request.IsActive,
            TrackStock = request.TrackStock,
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.Set<Product>().Add(product);
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(product, null);
    }

    public async Task<ProductDto> UpdateProductAsync(Guid id, UpsertProductRequest request, CancellationToken cancellationToken = default)
    {
        RequirePermission(Permissions.CatalogManage);
        ValidateProduct(request);
        var product = await _db.Set<Product>().SingleOrDefaultAsync(p => p.Id == id && !p.IsDeleted, cancellationToken)
                      ?? throw DomainException.NotFound("Product", id);
        var sku = request.Sku.Trim().ToUpperInvariant();
        var barcode = NormalizeOptional(request.Barcode);
        await EnsureUniqueAsync(sku, barcode, id, cancellationToken);
        await EnsureCategoryExistsAsync(request.CategoryId, cancellationToken);

        product.Sku = sku;
        product.Name = request.Name.Trim();
        product.Barcode = barcode;
        product.CategoryId = request.CategoryId;
        product.UnitName = request.UnitName.Trim();
        product.SalePrice = request.SalePrice;
        product.PurchasePrice = request.PurchasePrice;
        product.VatRate = request.VatRate;
        product.IsActive = request.IsActive;
        product.TrackStock = request.TrackStock;
        product.UpdatedAt = _clock.UtcNow;
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(product, null);
    }

    public async Task DeleteProductAsync(Guid id, CancellationToken cancellationToken = default)
    {
        RequirePermission(Permissions.CatalogManage);
        var product = await _db.Set<Product>().SingleOrDefaultAsync(p => p.Id == id && !p.IsDeleted, cancellationToken)
                      ?? throw DomainException.NotFound("Product", id);
        var now = _clock.UtcNow;
        product.IsDeleted = true;
        product.IsActive = false;
        product.DeletedAt = now;
        product.UpdatedAt = now;
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<CategoryDto>> ListCategoriesAsync(CancellationToken cancellationToken = default)
    {
        RequirePermission(Permissions.CatalogRead);
        return await _db.Set<Category>().AsNoTracking().Where(c => !c.IsDeleted)
            .OrderBy(c => c.Name)
            .Select(c => new CategoryDto(c.Id, c.Name, c.UpdatedAt))
            .ToListAsync(cancellationToken);
    }

    public async Task<CategoryDto> CreateCategoryAsync(string? name, CancellationToken cancellationToken = default)
    {
        RequirePermission(Permissions.CatalogManage);
        var normalized = RequireName(name);
        var orgId = RequireOrgId();
        var exists = await _db.Set<Category>().AnyAsync(c => c.Name.ToLower() == normalized.ToLower(), cancellationToken);
        if (exists) throw DomainException.Conflict("A category with this name already exists.");
        var now = _clock.UtcNow;
        var category = new Category { OrgId = orgId, Name = normalized, CreatedAt = now, UpdatedAt = now };
        _db.Set<Category>().Add(category);
        await _db.SaveChangesAsync(cancellationToken);
        return new CategoryDto(category.Id, category.Name, category.UpdatedAt);
    }

    public async Task<CategoryDto> UpdateCategoryAsync(Guid id, string? name, CancellationToken cancellationToken = default)
    {
        RequirePermission(Permissions.CatalogManage);
        var normalized = RequireName(name);
        var category = await _db.Set<Category>().SingleOrDefaultAsync(c => c.Id == id && !c.IsDeleted, cancellationToken)
                       ?? throw DomainException.NotFound("Category", id);
        var exists = await _db.Set<Category>().AnyAsync(c => c.Id != id && c.Name.ToLower() == normalized.ToLower(), cancellationToken);
        if (exists) throw DomainException.Conflict("A category with this name already exists.");
        category.Name = normalized;
        category.UpdatedAt = _clock.UtcNow;
        await _db.SaveChangesAsync(cancellationToken);
        return new CategoryDto(category.Id, category.Name, category.UpdatedAt);
    }

    public async Task DeleteCategoryAsync(Guid id, CancellationToken cancellationToken = default)
    {
        RequirePermission(Permissions.CatalogManage);
        var category = await _db.Set<Category>().SingleOrDefaultAsync(c => c.Id == id && !c.IsDeleted, cancellationToken)
                       ?? throw DomainException.NotFound("Category", id);
        var now = _clock.UtcNow;
        category.IsDeleted = true;
        category.DeletedAt = now;
        category.UpdatedAt = now;
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, ProductSnapshot>> GetProductsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default)
    {
        if (productIds.Count == 0) return new Dictionary<Guid, ProductSnapshot>();
        var products = await _db.Set<Product>().AsNoTracking()
            .Where(p => productIds.Contains(p.Id))
            .ToListAsync(cancellationToken);
        return products.ToDictionary(p => p.Id, p => new ProductSnapshot(
            p.Id, p.OrgId, p.Sku, p.Name, p.Barcode, p.UnitName, p.SalePrice, p.PurchasePrice, p.VatRate, p.IsActive, p.TrackStock, p.IsDeleted));
    }

    public async Task<CatalogSyncBatch> GetChangesAsync(DateTimeOffset sinceUtc, string? cursor, int limit, CancellationToken cancellationToken = default)
    {
        var take = Math.Clamp(limit, 1, 500);
        DateTimeOffset afterTime;
        Guid afterId;
        if (SyncCursor.TryDecode(cursor, out var cursorTime, out var cursorId))
        {
            afterTime = cursorTime;
            afterId = cursorId;
        }
        else
        {
            afterTime = sinceUtc;
            afterId = Guid.Empty;
        }

        // Read products and categories independently with the same watermark tuple; combine and page deterministically.
        var productQuery = _db.Set<Product>().AsNoTracking()
            .Where(p => p.UpdatedAt > afterTime || (p.UpdatedAt == afterTime && p.Id.CompareTo(afterId) > 0))
            .OrderBy(p => p.UpdatedAt).ThenBy(p => p.Id);
        var categoryQuery = _db.Set<Category>().AsNoTracking()
            .Where(c => c.UpdatedAt > afterTime || (c.UpdatedAt == afterTime && c.Id.CompareTo(afterId) > 0))
            .OrderBy(c => c.UpdatedAt).ThenBy(c => c.Id);

        var products = await productQuery.Take(take + 1).ToListAsync(cancellationToken);
        var categories = await categoryQuery.Take(take + 1).ToListAsync(cancellationToken);

        var merged = new List<(DateTimeOffset UpdatedAt, Guid Id, Product? P, Category? C)>();
        merged.AddRange(products.Select(p => (p.UpdatedAt, p.Id, (Product?)p, (Category?)null)));
        merged.AddRange(categories.Select(c => (c.UpdatedAt, c.Id, (Product?)null, (Category?)c)));
        merged.Sort((a, b) =>
        {
            var cmp = a.UpdatedAt.CompareTo(b.UpdatedAt);
            return cmp != 0 ? cmp : a.Id.CompareTo(b.Id);
        });

        var hasMore = merged.Count > take;
        var page = merged.Take(take).ToList();
        var nextCursor = hasMore ? SyncCursor.Encode(page[^1].UpdatedAt, page[^1].Id) : null;

        return new CatalogSyncBatch(
            page.Where(x => x.P is not null).Select(x =>
            {
                var p = x.P!;
                return new CatalogProductChange(p.Id, p.Sku, p.Name, p.Barcode, p.CategoryId, p.UnitName, p.SalePrice, p.PurchasePrice, p.VatRate, p.IsActive, p.TrackStock, p.IsDeleted, p.UpdatedAt);
            }).ToList(),
            page.Where(x => x.C is not null).Select(x =>
            {
                var c = x.C!;
                return new CatalogCategoryChange(c.Id, c.Name, c.IsDeleted, c.UpdatedAt);
            }).ToList(),
            nextCursor,
            hasMore);
    }

    private static IOrderedQueryable<Product> ApplySort(IQueryable<Product> query, string? sort)
    {
        var descending = sort?.StartsWith("-", StringComparison.Ordinal) == true;
        var key = (sort ?? "name").TrimStart('-').ToLowerInvariant();
        return key switch
        {
            "sku" => descending ? query.OrderByDescending(p => p.Sku) : query.OrderBy(p => p.Sku),
            "saleprice" => descending ? query.OrderByDescending(p => p.SalePrice) : query.OrderBy(p => p.SalePrice),
            "updatedat" => descending ? query.OrderByDescending(p => p.UpdatedAt) : query.OrderBy(p => p.UpdatedAt),
            _ => descending ? query.OrderByDescending(p => p.Name) : query.OrderBy(p => p.Name)
        };
    }

    private void ValidateProduct(UpsertProductRequest request)
    {
        if (request is null) throw DomainException.Validation("Product body is required.");
        var sku = (request.Sku ?? string.Empty).Trim();
        if (!SkuPattern().IsMatch(sku)) throw DomainException.Validation("SKU must be 1-50 characters (letters, digits, dot, underscore or hyphen).");
        var name = (request.Name ?? string.Empty).Trim();
        if (name.Length is < 1 or > 200) throw DomainException.Validation("Product name must be 1-200 characters.");
        var barcode = (request.Barcode ?? string.Empty).Trim();
        if (barcode.Length > 64) throw DomainException.Validation("Barcode must be at most 64 characters.");
        var unit = (request.UnitName ?? string.Empty).Trim();
        if (unit.Length is < 1 or > 30) throw DomainException.Validation("Unit name must be 1-30 characters.");
        if (request.SalePrice < 0m || request.SalePrice > MoneyMath.MaxMoney || !MoneyMath.HasMoneyScale(request.SalePrice))
            throw DomainException.Validation("Sale price must be a non-negative amount with at most 2 decimal places.");
        if (request.PurchasePrice < 0m || request.PurchasePrice > MoneyMath.MaxMoney || !MoneyMath.HasQuantityScale(request.PurchasePrice))
            throw DomainException.Validation("Purchase cost must be a non-negative amount with at most 4 decimal places.");
        if (request.VatRate < 0m || request.VatRate > 100m || request.VatRate != MoneyMath.RoundRate(request.VatRate))
            throw DomainException.Validation("VAT rate must be between 0 and 100 with at most 2 decimal places.");
    }

    private async Task EnsureUniqueAsync(string sku, string? barcode, Guid? excludeId, CancellationToken cancellationToken)
    {
        var skuExists = await _db.Set<Product>().AnyAsync(p => p.Id != excludeId && p.Sku == sku && !p.IsDeleted, cancellationToken);
        if (skuExists) throw DomainException.Conflict($"A product with SKU '{sku}' already exists.");
        if (barcode is not null)
        {
            var barcodeExists = await _db.Set<Product>().AnyAsync(p => p.Id != excludeId && p.Barcode == barcode && !p.IsDeleted, cancellationToken);
            if (barcodeExists) throw DomainException.Conflict($"A product with barcode '{barcode}' already exists.");
        }
    }

    private async Task EnsureCategoryExistsAsync(Guid? categoryId, CancellationToken cancellationToken)
    {
        if (!categoryId.HasValue) return;
        var exists = await _db.Set<Category>().AnyAsync(c => c.Id == categoryId.Value && !c.IsDeleted, cancellationToken);
        if (!exists) throw DomainException.Validation("Category does not exist.");
    }

    private static string RequireName(string? name)
    {
        var normalized = (name ?? string.Empty).Trim();
        if (normalized.Length is < 1 or > 120) throw DomainException.Validation("Category name must be 1-120 characters.");
        return normalized;
    }

    private static string? NormalizeOptional(string? value)
    {
        var text = value?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private static ProductDto ToDto(Product p, string? categoryName) =>
        new(p.Id, p.Sku, p.Name, p.Barcode, p.CategoryId, categoryName, p.UnitName, p.SalePrice, p.PurchasePrice, p.VatRate, p.IsActive, p.TrackStock, p.CreatedAt, p.UpdatedAt);

    private Guid RequireOrgId() => _currentUser.OrgId ?? throw new DomainException(ErrorCodes.Unauthenticated, "Authentication is required.", 401);

    private void RequirePermission(string permission)
    {
        if (!_currentUser.IsAuthenticated) throw new DomainException(ErrorCodes.Unauthenticated, "Authentication is required.", 401);
        if (!_currentUser.HasPermission(permission)) throw DomainException.Forbidden();
    }

    [GeneratedRegex("^[A-Za-z0-9._-]{1,50}$", RegexOptions.CultureInvariant)]
    private static partial Regex SkuPattern();
}
