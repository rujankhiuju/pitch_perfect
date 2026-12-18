using Ims.Modules.Catalog;
using Ims.Shared.Contracts;
using Ims.Shared.Pagination;
using Ims.Shared.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ims.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1")]
public sealed class CatalogController : ControllerBase
{
    private readonly CatalogService _catalog;
    private readonly ICatalogSyncSource _syncSource;

    public CatalogController(CatalogService catalog, ICatalogSyncSource syncSource)
    {
        _catalog = catalog;
        _syncSource = syncSource;
    }

    [HttpGet("products")]
    public async Task<ActionResult<PagedProductsDto>> ListProducts(
        [FromQuery] string? search,
        [FromQuery] Guid? categoryId,
        [FromQuery] bool activeOnly = false,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? sort = null,
        CancellationToken cancellationToken = default) =>
        Ok(await _catalog.ListProductsAsync(search, categoryId, activeOnly, new PageRequest(page, pageSize, sort), cancellationToken));

    [HttpGet("products/{id:guid}")]
    public async Task<ActionResult<ProductDto>> GetProduct(Guid id, CancellationToken cancellationToken) =>
        Ok(await _catalog.GetProductAsync(id, cancellationToken));

    [HttpPost("products")]
    public async Task<ActionResult<ProductDto>> CreateProduct([FromBody] UpsertProductRequest request, CancellationToken cancellationToken)
    {
        var product = await _catalog.CreateProductAsync(request, cancellationToken);
        return CreatedAtAction(nameof(GetProduct), new { id = product.Id }, product);
    }

    [HttpPut("products/{id:guid}")]
    public async Task<ActionResult<ProductDto>> UpdateProduct(Guid id, [FromBody] UpsertProductRequest request, CancellationToken cancellationToken) =>
        Ok(await _catalog.UpdateProductAsync(id, request, cancellationToken));

    [HttpDelete("products/{id:guid}")]
    public async Task<IActionResult> DeleteProduct(Guid id, CancellationToken cancellationToken)
    {
        await _catalog.DeleteProductAsync(id, cancellationToken);
        return NoContent();
    }

    [HttpGet("categories")]
    public async Task<ActionResult<IReadOnlyList<CategoryDto>>> ListCategories(CancellationToken cancellationToken) =>
        Ok(await _catalog.ListCategoriesAsync(cancellationToken));

    [HttpPost("categories")]
    public async Task<ActionResult<CategoryDto>> CreateCategory([FromBody] CategoryRequest request, CancellationToken cancellationToken) =>
        Ok(await _catalog.CreateCategoryAsync(request.Name, cancellationToken));

    [HttpPut("categories/{id:guid}")]
    public async Task<ActionResult<CategoryDto>> UpdateCategory(Guid id, [FromBody] CategoryRequest request, CancellationToken cancellationToken) =>
        Ok(await _catalog.UpdateCategoryAsync(id, request.Name, cancellationToken));

    [HttpDelete("categories/{id:guid}")]
    public async Task<IActionResult> DeleteCategory(Guid id, CancellationToken cancellationToken)
    {
        await _catalog.DeleteCategoryAsync(id, cancellationToken);
        return NoContent();
    }

    [HttpGet("catalog/changes")]
    public async Task<ActionResult<CatalogSyncBatch>> Changes(
        [FromQuery] DateTimeOffset? sinceUtc,
        [FromQuery] string? cursor,
        [FromQuery] int limit = 100,
        CancellationToken cancellationToken = default) =>
        Ok(await _syncSource.GetChangesAsync(sinceUtc ?? DateTimeOffset.UnixEpoch, cursor, limit, cancellationToken));

    public sealed record CategoryRequest(string Name);
}
