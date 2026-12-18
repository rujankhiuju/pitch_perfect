using Ims.Modules.Purchase;
using Ims.Shared.Contracts;
using Ims.Shared.Pagination;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ims.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1")]
public sealed class PurchaseController : ControllerBase
{
    private readonly PurchaseService _purchase;

    public PurchaseController(PurchaseService purchase) => _purchase = purchase;

    [HttpPost("purchase-bills")]
    public async Task<ActionResult<PostedPurchaseBillResult>> PostBill([FromBody] PostPurchaseBillInput request, CancellationToken cancellationToken)
    {
        var result = await _purchase.PostAsync(request, cancellationToken);
        return Created($"/api/v1/purchase-bills/{result.BillId}", result);
    }

    [HttpGet("purchase-bills")]
    public async Task<ActionResult<PagedPurchaseBillsDto>> ListBills(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? sort = null,
        [FromQuery] string? search = null,
        [FromQuery] DateTimeOffset? fromUtc = null,
        [FromQuery] DateTimeOffset? toUtc = null,
        CancellationToken cancellationToken = default) =>
        Ok(await _purchase.ListBillsAsync(new PageRequest(page, pageSize, sort, search), fromUtc, toUtc, search, cancellationToken));

    [HttpGet("purchase-bills/{id:guid}")]
    public async Task<ActionResult<PurchaseBillDetailDto>> GetBill(Guid id, CancellationToken cancellationToken) =>
        Ok(await _purchase.GetBillAsync(id, cancellationToken));

    [HttpGet("suppliers")]
    public async Task<ActionResult<IReadOnlyList<SupplierDto>>> ListSuppliers(CancellationToken cancellationToken) =>
        Ok(await _purchase.ListSuppliersAsync(cancellationToken));

    [HttpPost("suppliers")]
    public async Task<ActionResult<SupplierDto>> CreateSupplier([FromBody] UpsertSupplierRequest request, CancellationToken cancellationToken) =>
        Ok(await _purchase.CreateSupplierAsync(request, cancellationToken));

    [HttpPut("suppliers/{id:guid}")]
    public async Task<ActionResult<SupplierDto>> UpdateSupplier(Guid id, [FromBody] UpsertSupplierRequest request, CancellationToken cancellationToken) =>
        Ok(await _purchase.UpdateSupplierAsync(id, request, cancellationToken));
}
