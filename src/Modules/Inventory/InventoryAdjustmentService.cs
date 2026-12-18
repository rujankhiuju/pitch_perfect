using Ims.Shared.Contracts;
using Ims.Shared.Errors;
using Ims.Shared.Money;
using Ims.Shared.Security;
using Ims.Shared.Time;
using Microsoft.EntityFrameworkCore;

namespace Ims.Modules.Inventory;

public sealed class InventoryAdjustmentService
{
    private readonly DbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly IStoreSettingsProvider _settings;
    private readonly IStockService _stock;
    private readonly IDefaultWarehouseProvisioner _warehouses;

    public InventoryAdjustmentService(
        DbContext db,
        ICurrentUser currentUser,
        IClock clock,
        IStoreSettingsProvider settings,
        IStockService stock,
        IDefaultWarehouseProvisioner warehouses)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _settings = settings;
        _stock = stock;
        _warehouses = warehouses;
    }

    public async Task<StockAdjustmentResult> AdjustStockAsync(StockAdjustmentRequest request, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated) throw new DomainException(ErrorCodes.Unauthenticated, "Authentication is required.", 401);
        if (!_currentUser.HasPermission(Permissions.InventoryAdjust)) throw DomainException.Forbidden();
        if (request is null) throw DomainException.Validation("Adjustment body is required.");
        var reason = (request.Reason ?? string.Empty).Trim();
        if (reason.Length is < 1 or > 200) throw DomainException.Validation("Adjustment reason must be 1-200 characters.");
        if (request.Notes is { Length: > 500 }) throw DomainException.Validation("Adjustment notes must be at most 500 characters.");
        if (request.Lines is null || request.Lines.Count == 0) throw DomainException.Validation("At least one adjustment line is required.");
        if (request.Lines.Count > 500) throw DomainException.Validation("At most 500 adjustment lines are allowed.");

        var orgId = _currentUser.OrgId ?? throw new DomainException(ErrorCodes.Unauthenticated, "Authentication is required.", 401);
        var branchId = _currentUser.BranchId;
        var warehouseId = request.WarehouseId
            ?? (branchId.HasValue
                ? await _stock.GetDefaultWarehouseIdAsync(branchId.Value, cancellationToken)
                : await _warehouses.GetDefaultWarehouseIdForOrgAsync(orgId, null, cancellationToken))
            ?? throw new DomainException(ErrorCodes.ValidationFailed, "No warehouse is configured for this branch.", 422);
        var warehouse = await _db.Set<Warehouse>().AsNoTracking().SingleOrDefaultAsync(w => w.Id == warehouseId && !w.IsDeleted, cancellationToken)
                        ?? throw DomainException.Validation("Warehouse does not exist.");
        if (branchId.HasValue && warehouse.BranchId != branchId.Value)
            throw DomainException.Forbidden("You can only adjust stock for your assigned branch.");

        var snapshot = await _settings.GetSnapshotAsync(cancellationToken);
        var now = _clock.UtcNow;
        var adjustment = new StockAdjustment
        {
            OrgId = orgId,
            BranchId = warehouse.BranchId,
            WarehouseId = warehouse.Id,
            Reason = reason,
            Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
            AdjustedAtUtc = now,
            CreatedByUserId = _currentUser.UserId,
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.Set<StockAdjustment>().Add(adjustment);

        var movements = new List<StockMovementRequest>(request.Lines.Count);
        foreach (var line in request.Lines)
        {
            if (line.QuantityChange == 0m) throw DomainException.Validation("Adjustment quantity cannot be zero.");
            if (line.QuantityChange != MoneyMath.RoundQuantity(line.QuantityChange)) throw DomainException.Validation("Adjustment quantity supports at most 4 decimal places.");
            var cost = MoneyMath.RoundCost(line.UnitCost);
            if (cost < 0m) throw DomainException.Validation("Unit cost cannot be negative.");
            _db.Set<StockAdjustmentLine>().Add(new StockAdjustmentLine
            {
                OrgId = orgId,
                BranchId = warehouse.BranchId,
                AdjustmentId = adjustment.Id,
                ProductId = line.ProductId,
                QuantityChange = line.QuantityChange,
                UnitCost = cost
            });
            movements.Add(new StockMovementRequest(line.ProductId, warehouse.Id, line.QuantityChange, cost, "adjustment", adjustment.Id, null, now));
        }

        var results = await _stock.ApplyMovementsAsync(movements, snapshot.Preferences.AllowNegativeStock, cancellationToken);
        return new StockAdjustmentResult(adjustment.Id, warehouse.Id, results);
    }
}
