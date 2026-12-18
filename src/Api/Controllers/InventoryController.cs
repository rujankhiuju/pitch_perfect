using Ims.Api.Infrastructure;
using Ims.Modules.Inventory;
using Ims.Shared.Pagination;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ims.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1")]
public sealed class InventoryController : ControllerBase
{
    private readonly InventoryService _inventory;
    private readonly InventoryAdjustmentService _adjustments;
    private readonly IReauthService _reauth;

    public InventoryController(InventoryService inventory, InventoryAdjustmentService adjustments, IReauthService reauth)
    {
        _inventory = inventory;
        _adjustments = adjustments;
        _reauth = reauth;
    }

    [HttpGet("warehouses")]
    public async Task<ActionResult<IReadOnlyList<WarehouseDto>>> ListWarehouses(CancellationToken cancellationToken) =>
        Ok(await _inventory.ListWarehousesAsync(cancellationToken));

    [HttpPost("warehouses")]
    public async Task<ActionResult<WarehouseDto>> CreateWarehouse([FromBody] WarehouseRequest request, CancellationToken cancellationToken) =>
        Ok(await _inventory.CreateWarehouseAsync(request.BranchId, request.Name, request.IsDefault, cancellationToken));

    [HttpPut("warehouses/{id:guid}")]
    public async Task<ActionResult<WarehouseDto>> UpdateWarehouse(Guid id, [FromBody] WarehouseUpdateRequest request, CancellationToken cancellationToken) =>
        Ok(await _inventory.UpdateWarehouseAsync(id, request.Name, request.IsActive, request.IsDefault, cancellationToken));

    [HttpGet("stock/balances")]
    public async Task<ActionResult<IReadOnlyList<StockBalanceDto>>> ListBalances(
        [FromQuery] Guid? warehouseId, [FromQuery] Guid? productId, CancellationToken cancellationToken) =>
        Ok(await _inventory.ListBalancesAsync(warehouseId, productId, cancellationToken));

    [HttpGet("stock/ledger")]
    public async Task<ActionResult<PagedStockLedgerDto>> ListLedger(
        [FromQuery] Guid? productId,
        [FromQuery] Guid? warehouseId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? sort = null,
        CancellationToken cancellationToken = default) =>
        Ok(await _inventory.ListLedgerAsync(productId, warehouseId, new PageRequest(page, pageSize, sort), cancellationToken));

    [HttpPost("stock/adjustments")]
    public async Task<ActionResult<StockAdjustmentResult>> AdjustStock([FromBody] StockAdjustmentRequest request, CancellationToken cancellationToken)
    {
        await _reauth.RequireAsync("stock_adjustment", cancellationToken);
        var result = await _adjustments.AdjustStockAsync(request, cancellationToken);
        return Created($"/api/v1/stock/adjustments/{result.AdjustmentId}", result);
    }

    public sealed record WarehouseRequest(Guid? BranchId, string Name, bool IsDefault = false);
    public sealed record WarehouseUpdateRequest(string? Name, bool? IsActive, bool? IsDefault);
}
