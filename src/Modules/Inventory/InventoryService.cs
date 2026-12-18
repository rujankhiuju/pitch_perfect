using System.Data;
using System.Data.Common;
using Ims.Shared.Contracts;
using Ims.Shared.Errors;
using Ims.Shared.Money;
using Ims.Shared.Pagination;
using Ims.Shared.Security;
using Ims.Shared.Time;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Ims.Modules.Inventory;

public sealed class InventoryService : IStockService, IDefaultWarehouseProvisioner, IInventorySyncSource
{
    private readonly DbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly IBranchDirectory _branches;

    public InventoryService(DbContext db, ICurrentUser currentUser, IClock clock, IBranchDirectory branches)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _branches = branches;
    }

    public async Task<Guid> EnsureDefaultAsync(Guid branchId, string name, bool allowNegative = false, CancellationToken cancellationToken = default)
    {
        var orgId = RequireOrgId();
        var existing = await _db.Set<Warehouse>()
            .Where(w => w.BranchId == branchId && w.IsDefault && !w.IsDeleted)
            .Select(w => (Guid?)w.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (existing.HasValue) return existing.Value;

        var now = _clock.UtcNow;
        var warehouse = new Warehouse
        {
            OrgId = orgId,
            BranchId = branchId,
            Name = name.Trim(),
            AllowNegative = allowNegative,
            IsDefault = true,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.Set<Warehouse>().Add(warehouse);
        await _db.SaveChangesAsync(cancellationToken);
        return warehouse.Id;
    }

    public Task<Guid?> GetDefaultWarehouseIdAsync(Guid? branchId, CancellationToken cancellationToken = default) =>
        GetDefaultWarehouseIdForOrgAsync(RequireOrgId(), branchId ?? _currentUser.BranchId, cancellationToken);

    public async Task<Guid?> GetDefaultWarehouseIdForOrgAsync(Guid orgId, Guid? branchId, CancellationToken cancellationToken = default)
    {
        var query = _db.Set<Warehouse>().AsNoTracking().Where(w => w.OrgId == orgId && !w.IsDeleted && w.IsActive);
        if (branchId.HasValue) query = query.Where(w => w.BranchId == branchId.Value);
        var id = await query.OrderByDescending(w => w.IsDefault).ThenBy(w => w.CreatedAt)
            .Select(w => (Guid?)w.Id).FirstOrDefaultAsync(cancellationToken);
        return id;
    }

    public async Task<IReadOnlyList<WarehouseDto>> ListWarehousesAsync(CancellationToken cancellationToken = default)
    {
        RequirePermission(Permissions.InventoryRead);
        var list = await _db.Set<Warehouse>().AsNoTracking()
            .Where(w => !w.IsDeleted)
            .OrderByDescending(w => w.IsDefault).ThenBy(w => w.Name)
            .ToListAsync(cancellationToken);
        return list.Select(w => new WarehouseDto(w.Id, w.BranchId, w.Name, w.IsDefault, w.IsActive)).ToList();
    }

    public async Task<WarehouseDto> CreateWarehouseAsync(Guid? branchId, string? name, bool isDefault, CancellationToken cancellationToken = default)
    {
        RequirePermission(Permissions.InventoryAdjust);
        var orgId = RequireOrgId();
        var normalized = (name ?? string.Empty).Trim();
        if (normalized.Length is < 1 or > 200) throw DomainException.Validation("Warehouse name must be 1-200 characters.");
        var effectiveBranch = branchId ?? _currentUser.BranchId ?? throw DomainException.Validation("Branch is required.");
        var branchExists = await _branches.ExistsAsync(effectiveBranch, cancellationToken);
        if (!branchExists) throw DomainException.Validation("Branch does not exist.");

        var duplicate = await _db.Set<Warehouse>().AnyAsync(w => w.BranchId == effectiveBranch && w.Name.ToLower() == normalized.ToLower() && !w.IsDeleted, cancellationToken);
        if (duplicate) throw DomainException.Conflict("A warehouse with this name already exists in the branch.");

        var now = _clock.UtcNow;
        if (isDefault)
        {
            var others = await _db.Set<Warehouse>().Where(w => w.BranchId == effectiveBranch && w.IsDefault && !w.IsDeleted).ToListAsync(cancellationToken);
            foreach (var other in others) { other.IsDefault = false; other.UpdatedAt = now; }
        }
        var warehouse = new Warehouse
        {
            OrgId = orgId,
            BranchId = effectiveBranch,
            Name = normalized,
            IsDefault = isDefault,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.Set<Warehouse>().Add(warehouse);
        await _db.SaveChangesAsync(cancellationToken);
        return new WarehouseDto(warehouse.Id, warehouse.BranchId, warehouse.Name, warehouse.IsDefault, warehouse.IsActive);
    }

    public async Task<WarehouseDto> UpdateWarehouseAsync(Guid id, string? name, bool? isActive, bool? isDefault, CancellationToken cancellationToken = default)
    {
        RequirePermission(Permissions.InventoryAdjust);
        var warehouse = await _db.Set<Warehouse>().SingleOrDefaultAsync(w => w.Id == id && !w.IsDeleted, cancellationToken)
                        ?? throw DomainException.NotFound("Warehouse", id);
        var now = _clock.UtcNow;
        if (name is not null)
        {
            var normalized = name.Trim();
            if (normalized.Length is < 1 or > 200) throw DomainException.Validation("Warehouse name must be 1-200 characters.");
            var duplicate = await _db.Set<Warehouse>().AnyAsync(w => w.Id != id && w.BranchId == warehouse.BranchId && w.Name.ToLower() == normalized.ToLower() && !w.IsDeleted, cancellationToken);
            if (duplicate) throw DomainException.Conflict("A warehouse with this name already exists in the branch.");
            warehouse.Name = normalized;
        }
        if (isActive.HasValue) warehouse.IsActive = isActive.Value;
        if (isDefault == true)
        {
            var others = await _db.Set<Warehouse>().Where(w => w.BranchId == warehouse.BranchId && w.IsDefault && w.Id != id && !w.IsDeleted).ToListAsync(cancellationToken);
            foreach (var other in others) { other.IsDefault = false; other.UpdatedAt = now; }
            warehouse.IsDefault = true;
        }
        else if (isDefault == false)
        {
            warehouse.IsDefault = false;
        }
        warehouse.UpdatedAt = now;
        await _db.SaveChangesAsync(cancellationToken);
        return new WarehouseDto(warehouse.Id, warehouse.BranchId, warehouse.Name, warehouse.IsDefault, warehouse.IsActive);
    }

    public async Task<IReadOnlyList<StockMovementResult>> ApplyMovementsAsync(
        IReadOnlyList<StockMovementRequest> movements,
        bool allowNegativeStock,
        CancellationToken cancellationToken = default)
    {
        if (movements is null || movements.Count == 0) return Array.Empty<StockMovementResult>();
        var orgId = RequireOrgId();
        EnsureActiveTransaction();

        var defaultWarehouseId = await GetDefaultWarehouseIdAsync(null, cancellationToken)
                                 ?? throw new DomainException(ErrorCodes.ValidationFailed, "No warehouse is configured for this branch.", 422);

        var enriched = new List<MovementWork>(movements.Count);
        var warehouseIds = new HashSet<Guid>();
        for (var i = 0; i < movements.Count; i++)
        {
            var m = movements[i];
            if (m.ProductId == Guid.Empty) throw DomainException.Validation("Product is required for stock movement.");
            if (m.Quantity == 0m) throw DomainException.Validation("Stock movement quantity cannot be zero.");
            if (m.Quantity != MoneyMath.RoundQuantity(m.Quantity)) throw DomainException.Validation("Stock quantity supports at most 4 decimal places.");
            var unitCost = MoneyMath.RoundCost(m.UnitCost);
            if (unitCost < 0m) throw DomainException.Validation("Unit cost cannot be negative.");
            var warehouseId = m.WarehouseId ?? defaultWarehouseId;
            warehouseIds.Add(warehouseId);
            enriched.Add(new MovementWork(i, m with { WarehouseId = warehouseId, UnitCost = unitCost, OccurredAtUtc = m.OccurredAtUtc == default ? _clock.UtcNow : m.OccurredAtUtc.ToUniversalTime() }));
        }

        var warehouses = await _db.Set<Warehouse>().AsNoTracking()
            .Where(w => warehouseIds.Contains(w.Id) && !w.IsDeleted)
            .ToDictionaryAsync(w => w.Id, cancellationToken);
        foreach (var warehouseId in warehouseIds)
        {
            if (!warehouses.ContainsKey(warehouseId))
                throw DomainException.Validation("Warehouse does not exist.", new Dictionary<string, object?> { ["warehouseId"] = warehouseId });
        }

        // 1. Ensure balance rows exist and lock all of them in deterministic (warehouse, product) order.
        var keys = enriched
            .Select(w => (WarehouseId: w.Movement.WarehouseId!.Value, w.Movement.ProductId))
            .Distinct()
            .OrderBy(k => k.WarehouseId)
            .ThenBy(k => k.ProductId)
            .ToList();
        var balanceIds = new Dictionary<(Guid, Guid), Guid>(keys.Count);
        foreach (var key in keys)
        {
            var branchId = warehouses[key.WarehouseId].BranchId;
            var balanceId = await EnsureAndLockBalanceAsync(orgId, branchId, key.WarehouseId, key.ProductId, cancellationToken);
            balanceIds[key] = balanceId;
        }

        // 2. Load tracked balance rows (locks are already held by this transaction).
        var ids = balanceIds.Values.ToList();
        var balances = await _db.Set<StockBalance>().Where(b => ids.Contains(b.Id)).ToDictionaryAsync(b => b.Id, cancellationToken);
        var balanceByKey = balanceIds.ToDictionary(kv => kv.Key, kv => balances[kv.Value]);

        var results = new List<StockMovementResult>(enriched.Count);
        var now = _clock.UtcNow;
        foreach (var work in enriched)
        {
            var m = work.Movement;
            var warehouse = warehouses[m.WarehouseId!.Value];
            var key = (warehouse.Id, m.ProductId);
            var balance = balanceByKey[key];
            var before = balance.Quantity;
            var after = MoneyMath.RoundQuantity(before + m.Quantity);
            if (after < 0m && !allowNegativeStock)
            {
                throw new DomainException(
                    ErrorCodes.InsufficientStock,
                    $"Insufficient stock for product {m.ProductId} in warehouse {warehouse.Name}: available {MoneyMath.FormatQuantity(before)}, requested {MoneyMath.FormatQuantity(-m.Quantity)}.",
                    409,
                    new Dictionary<string, object?>
                    {
                        ["productId"] = m.ProductId,
                        ["warehouseId"] = warehouse.Id,
                        ["available"] = before,
                        ["requested"] = -m.Quantity
                    });
            }

            balance.Quantity = after;
            balance.UpdatedAt = now;
            var oversell = after < 0m;
            _db.Set<StockLedger>().Add(new StockLedger
            {
                OrgId = orgId,
                BranchId = warehouse.BranchId,
                WarehouseId = warehouse.Id,
                ProductId = m.ProductId,
                QuantityChange = m.Quantity,
                BalanceAfter = after,
                UnitCost = m.UnitCost,
                ReferenceType = m.ReferenceType,
                ReferenceId = m.ReferenceId,
                ReferenceNumber = m.ReferenceNumber,
                Notes = m.Notes,
                OccurredAtUtc = m.OccurredAtUtc,
                CreatedAt = now
            });
            results.Add(new StockMovementResult(m.ProductId, warehouse.Id, before, after, oversell));
        }

        await _db.SaveChangesAsync(cancellationToken);
        return results;
    }

    public async Task<IReadOnlyList<StockBalanceDto>> ListBalancesAsync(Guid? warehouseId, Guid? productId, CancellationToken cancellationToken = default)
    {
        RequirePermission(Permissions.InventoryRead);
        var query = _db.Set<StockBalance>().AsNoTracking().AsQueryable();
        if (warehouseId.HasValue) query = query.Where(b => b.WarehouseId == warehouseId.Value);
        if (productId.HasValue) query = query.Where(b => b.ProductId == productId.Value);
        var balances = await query.OrderByDescending(b => b.UpdatedAt).Take(500).ToListAsync(cancellationToken);
        var warehouseIds = balances.Select(b => b.WarehouseId).Distinct().ToList();
        var names = await _db.Set<Warehouse>().AsNoTracking().Where(w => warehouseIds.Contains(w.Id))
            .ToDictionaryAsync(w => w.Id, w => w.Name, cancellationToken);
        return balances.Select(b => new StockBalanceDto(b.ProductId, b.WarehouseId, names.GetValueOrDefault(b.WarehouseId, string.Empty), b.Quantity, b.UpdatedAt)).ToList();
    }

    public async Task<PagedStockLedgerDto> ListLedgerAsync(Guid? productId, Guid? warehouseId, PageRequest page, CancellationToken cancellationToken = default)
    {
        RequirePermission(Permissions.InventoryRead);
        var query = _db.Set<StockLedger>().AsNoTracking().AsQueryable();
        if (productId.HasValue) query = query.Where(l => l.ProductId == productId.Value);
        if (warehouseId.HasValue) query = query.Where(l => l.WarehouseId == warehouseId.Value);
        var total = await query.CountAsync(cancellationToken);
        var rows = await query.OrderByDescending(l => l.OccurredAtUtc).ThenByDescending(l => l.CreatedAt)
            .Skip(page.Skip).Take(page.NormalizedPageSize).ToListAsync(cancellationToken);
        var warehouseIds = rows.Select(r => r.WarehouseId).Distinct().ToList();
        var names = await _db.Set<Warehouse>().AsNoTracking().Where(w => warehouseIds.Contains(w.Id))
            .ToDictionaryAsync(w => w.Id, w => w.Name, cancellationToken);
        var items = rows.Select(l => new StockLedgerDto(
            l.Id, l.ProductId, l.WarehouseId, names.GetValueOrDefault(l.WarehouseId, string.Empty),
            l.QuantityChange, l.BalanceAfter, l.UnitCost, l.ReferenceType, l.ReferenceId, l.ReferenceNumber, l.Notes, l.OccurredAtUtc)).ToList();
        return new PagedStockLedgerDto(items, page.NormalizedPage, page.NormalizedPageSize, total, (int)Math.Ceiling(total / (double)page.NormalizedPageSize));
    }

    public async Task<WarehouseSyncBatch> GetWarehouseChangesAsync(string? cursor, int limit, CancellationToken cancellationToken = default)
    {
        var take = Math.Clamp(limit, 1, 500);
        DateTimeOffset afterTime = DateTimeOffset.MinValue;
        Guid afterId = Guid.Empty;
        if (!string.IsNullOrWhiteSpace(cursor) && !SyncCursor.TryDecode(cursor, out afterTime, out afterId))
            throw DomainException.Validation("Sync cursor is invalid.");

        var rows = await _db.Set<Warehouse>().AsNoTracking()
            .Where(w => w.UpdatedAt > afterTime || (w.UpdatedAt == afterTime && w.Id.CompareTo(afterId) > 0))
            .OrderBy(w => w.UpdatedAt).ThenBy(w => w.Id)
            .Take(take + 1)
            .ToListAsync(cancellationToken);
        var hasMore = rows.Count > take;
        var page = rows.Take(take).ToList();
        var next = hasMore ? SyncCursor.Encode(page[^1].UpdatedAt, page[^1].Id) : null;
        return new WarehouseSyncBatch(
            page.Select(w => new WarehouseChange(w.Id, w.BranchId, w.Name, w.IsDefault, w.IsActive, w.IsDeleted, w.UpdatedAt)).ToList(),
            next,
            hasMore);
    }

    private async Task<Guid> EnsureAndLockBalanceAsync(Guid orgId, Guid branchId, Guid warehouseId, Guid productId, CancellationToken cancellationToken)
    {
        var transaction = _db.Database.CurrentTransaction ?? throw new InvalidOperationException("An active transaction is required.");
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose) await connection.OpenAsync(cancellationToken);
        try
        {
            var now = _clock.UtcNow;
            await using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction.GetDbTransaction();
                insert.CommandText = """
                    INSERT INTO inventory.stock_balances (id, org_id, branch_id, warehouse_id, product_id, quantity, created_at, updated_at)
                    VALUES (@id, @org, @branch, @warehouse, @product, 0, @now, @now)
                    ON CONFLICT (org_id, warehouse_id, product_id) DO NOTHING
                    """;
                AddParameter(insert, "id", Guid.NewGuid());
                AddParameter(insert, "org", orgId);
                AddParameter(insert, "branch", branchId);
                AddParameter(insert, "warehouse", warehouseId);
                AddParameter(insert, "product", productId);
                AddParameter(insert, "now", now);
                await insert.ExecuteNonQueryAsync(cancellationToken);
            }

            await using var lockCommand = connection.CreateCommand();
            lockCommand.Transaction = transaction.GetDbTransaction();
            lockCommand.CommandText = """
                SELECT id FROM inventory.stock_balances
                WHERE org_id = @org AND warehouse_id = @warehouse AND product_id = @product
                FOR UPDATE
                """;
            AddParameter(lockCommand, "org", orgId);
            AddParameter(lockCommand, "warehouse", warehouseId);
            AddParameter(lockCommand, "product", productId);
            var result = await lockCommand.ExecuteScalarAsync(cancellationToken);
            if (result is not Guid id) throw new InvalidOperationException("Failed to lock stock balance row.");
            return id;
        }
        finally
        {
            if (shouldClose) await connection.CloseAsync();
        }
    }

    private void EnsureActiveTransaction()
    {
        if (_db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Stock movements must run inside a database transaction.");
    }

    private static void AddParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private Guid RequireOrgId() => _currentUser.OrgId ?? throw new DomainException(ErrorCodes.Unauthenticated, "Authentication is required.", 401);

    private void RequirePermission(string permission)
    {
        if (!_currentUser.IsAuthenticated) throw new DomainException(ErrorCodes.Unauthenticated, "Authentication is required.", 401);
        if (!_currentUser.HasPermission(permission)) throw DomainException.Forbidden();
    }

    private sealed record MovementWork(int Index, StockMovementRequest Movement);
}
