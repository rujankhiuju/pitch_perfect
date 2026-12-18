using System.Text.Json;
using Ims.Shared.Contracts;
using Ims.Shared.Errors;
using Ims.Shared.Pagination;
using Ims.Shared.Security;
using Ims.Shared.Time;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Ims.Modules.Sync;

public sealed class SyncService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private const string InvoiceScope = "sales.invoice.post";

    private readonly DbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly ITenantContextSetter _tenantSetter;
    private readonly IInvoicePostingService _invoices;
    private readonly IInvoiceNumberService _numbers;
    private readonly ICatalogSyncSource _catalogChanges;
    private readonly IInventorySyncSource _inventoryChanges;
    private readonly IStoreSettingsProvider _settings;

    public SyncService(
        DbContext db,
        ICurrentUser currentUser,
        IClock clock,
        ITenantContextSetter tenantSetter,
        IInvoicePostingService invoices,
        IInvoiceNumberService numbers,
        ICatalogSyncSource catalogChanges,
        IInventorySyncSource inventoryChanges,
        IStoreSettingsProvider settings)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _tenantSetter = tenantSetter;
        _invoices = invoices;
        _numbers = numbers;
        _catalogChanges = catalogChanges;
        _inventoryChanges = inventoryChanges;
        _settings = settings;
    }

    public async Task<ReservedNumberBlock> ReserveNumberBlockAsync(AllocateNumberBlockInput input, CancellationToken cancellationToken = default)
    {
        Require(Permissions.SyncManage);
        if (_db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Reserving a number block requires an active transaction.");
        await _numbers.CancelExpiredBlocksAsync(cancellationToken);
        return await _numbers.ReserveBlockAsync(input, cancellationToken);
    }

    public async Task CancelExpiredBlocksAsync(CancellationToken cancellationToken = default)
    {
        Require(Permissions.SyncManage);
        if (_db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Cancelling expired blocks requires an active transaction.");
        await _numbers.CancelExpiredBlocksAsync(cancellationToken);
    }

    public async Task<SyncPushResponse> PushAsync(SyncPushRequest request, CancellationToken cancellationToken = default)
    {
        RequireAny(Permissions.SyncManage, Permissions.SalesSell);
        if (request is null) throw DomainException.Validation("Sync push body is required.");
        if (request.Items is null || request.Items.Count == 0) throw DomainException.Validation("At least one offline sale item is required.");
        if (request.Items.Count > 200) throw DomainException.Validation("At most 200 offline sale items are allowed per push.");

        var results = new List<SyncPushItemResult>(request.Items.Count);
        var accepted = 0;
        var replayed = 0;
        var failed = 0;
        for (var i = 0; i < request.Items.Count; i++)
        {
            var item = request.Items[i];
            var result = await ProcessItemAsync(i, request.DeviceId, item, cancellationToken);
            results.Add(result);
            switch (result.Status)
            {
                case "accepted": accepted++; break;
                case "replayed": replayed++; break;
                default: failed++; break;
            }
        }
        return new SyncPushResponse(results, accepted, replayed, failed);
    }

    public async Task<PagedSyncFailedItemsDto> ListFailedAsync(PageRequest page, bool includeResolved = false, CancellationToken cancellationToken = default)
    {
        Require(Permissions.SyncManage);
        var query = _db.Set<SyncFailedItem>().AsNoTracking().AsQueryable();
        if (!includeResolved) query = query.Where(f => f.Status == SyncFailureStatuses.Failed);
        var total = await query.CountAsync(cancellationToken);
        var rows = await query.OrderByDescending(f => f.UpdatedAt).ThenByDescending(f => f.Id)
            .Skip(page.Skip).Take(page.NormalizedPageSize).ToListAsync(cancellationToken);
        var items = rows.Select(f => new SyncFailedItemDto(f.Id, f.BranchId, f.DeviceId, f.IdempotencyKey, f.PayloadJson,
            f.ErrorCode, f.ErrorMessage, f.ErrorDetailsJson, f.Attempts, f.Status, f.CreatedAt, f.UpdatedAt, f.LastAttemptAt)).ToList();
        return new PagedSyncFailedItemsDto(items, page.NormalizedPage, page.NormalizedPageSize, total,
            (int)Math.Ceiling(total / (double)page.NormalizedPageSize));
    }

    public async Task<SyncPushItemResult> RetryFailedAsync(Guid id, OfflineSaleSyncItem? corrected, CancellationToken cancellationToken = default)
    {
        RequireAny(Permissions.SyncManage, Permissions.SalesSell);
        var ownsTransaction = _db.Database.CurrentTransaction is null;
        IDbContextTransaction? tx = null;
        if (ownsTransaction)
        {
            tx = await _db.Database.BeginTransactionAsync(cancellationToken);
            await _tenantSetter.SetTenantAsync(_currentUser.OrgId!.Value, _currentUser.BranchId, cancellationToken);
        }
        try
        {
            var failed = await _db.Set<SyncFailedItem>().AsNoTracking().SingleOrDefaultAsync(f => f.Id == id, cancellationToken)
                         ?? throw DomainException.NotFound("Failed sync item", id);
            if (failed.Status != SyncFailureStatuses.Failed)
                throw new DomainException(ErrorCodes.InvalidState, "Only failed sync items can be retried.", 409);
            OfflineSaleSyncItem item;
            if (corrected is null)
            {
                try
                {
                    item = JsonSerializer.Deserialize<OfflineSaleSyncItem>(failed.PayloadJson, JsonOptions)
                           ?? throw new DomainException(ErrorCodes.InvalidState, "Stored sync payload is invalid.", 500);
                }
                catch (JsonException ex)
                {
                    throw new DomainException(ErrorCodes.InvalidState, "Stored sync payload is invalid.", 500, inner: ex);
                }
                if (string.IsNullOrWhiteSpace(item.IdempotencyKey)) item = item with { IdempotencyKey = failed.IdempotencyKey };
            }
            else
            {
                item = corrected with { IdempotencyKey = failed.IdempotencyKey };
                if (item.Invoice is null)
                    throw DomainException.Validation("Retry payload must include an invoice.");
            }
            var result = await ProcessItemAsync(0, item.Invoice.DeviceId ?? failed.DeviceId, item, cancellationToken);
            if (tx is not null) await tx.CommitAsync(cancellationToken);
            return result;
        }
        finally
        {
            if (tx is not null) await tx.DisposeAsync();
        }
    }

    public async Task<SyncPullResponse> PullAsync(SyncPullRequest request, CancellationToken cancellationToken = default)
    {
        Require(Permissions.SyncManage);
        if (_db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Sync pull requires an active transaction.");
        var limit = Math.Clamp(request?.Limit ?? 100, 1, 200);
        var since = (request?.SinceUtc ?? DateTimeOffset.UnixEpoch).ToUniversalTime();
        string effectiveCursor;
        if (!string.IsNullOrWhiteSpace(request?.Cursor))
        {
            if (!SyncCursor.TryDecode(request.Cursor, out _, out _))
                throw DomainException.Validation("Sync cursor is invalid.");
            effectiveCursor = request.Cursor!;
        }
        else
        {
            effectiveCursor = SyncCursor.Encode(since, Guid.Empty);
        }

        // Sequential on purpose: both query sources share the scoped DbContext, which is not thread-safe.
        var catalog = await _catalogChanges.GetChangesAsync(since, effectiveCursor, limit + 1, cancellationToken);
        var inventory = await _inventoryChanges.GetWarehouseChangesAsync(effectiveCursor, limit + 1, cancellationToken);

        var merged = new List<ChangeEntry>();
        merged.AddRange(catalog.Products.Select(p => new ChangeEntry(p.UpdatedAt, p.Id, p, null, null)));
        merged.AddRange(catalog.Categories.Select(c => new ChangeEntry(c.UpdatedAt, c.Id, null, c, null)));
        merged.AddRange(inventory.Warehouses.Select(w => new ChangeEntry(w.UpdatedAt, w.Id, null, null, w)));
        merged.Sort((a, b) =>
        {
            var cmp = a.UpdatedAt.CompareTo(b.UpdatedAt);
            return cmp != 0 ? cmp : a.Id.CompareTo(b.Id);
        });

        var hasMore = merged.Count > limit;
        var page = merged.Take(limit).ToList();
        var nextCursor = hasMore ? SyncCursor.Encode(page[^1].UpdatedAt, page[^1].Id) : null;
        var store = await _settings.GetSnapshotAsync(cancellationToken);
        return new SyncPullResponse(
            store,
            page.Where(x => x.Product is not null).Select(x => x.Product!).ToList(),
            page.Where(x => x.Category is not null).Select(x => x.Category!).ToList(),
            page.Where(x => x.Warehouse is not null).Select(x => x.Warehouse!).ToList(),
            nextCursor,
            hasMore,
            _clock.UtcNow);
    }

    private async Task<SyncPushItemResult> ProcessItemAsync(int index, Guid? deviceId, OfflineSaleSyncItem item, CancellationToken cancellationToken)
    {
        var key = (item?.IdempotencyKey ?? string.Empty).Trim();
        if (item is null || item.Invoice is null)
            return await FailureResultAsync(index, key, deviceId, item, "validation_failed", "Offline sale item and invoice are required.", null, cancellationToken);
        if (key.Length is < 1 or > 100)
            return await FailureResultAsync(index, key, deviceId, item, "validation_failed", "Idempotency key is required and must be at most 100 characters.", null, cancellationToken);

        var normalized = item with
        {
            IdempotencyKey = key,
            Invoice = item.Invoice with
            {
                Source = "offline",
                AllowOversell = true,
                DeviceId = deviceId ?? item.Invoice.DeviceId,
                IdempotencyKey = key
            }
        };

        var orgId = RequireOrgId();
        var ambient = _db.Database.CurrentTransaction;
        IDbContextTransaction? ownedTransaction = null;
        string? savepoint = null;
        try
        {
            if (ambient is null)
            {
                ownedTransaction = await _db.Database.BeginTransactionAsync(cancellationToken);
                await _tenantSetter.SetTenantAsync(orgId, normalized.Invoice.BranchId ?? _currentUser.BranchId, cancellationToken);
            }
            else
            {
                savepoint = "sync_item_" + Guid.NewGuid().ToString("N");
                await ambient.CreateSavepointAsync(savepoint, cancellationToken);
            }

            var posted = await _invoices.PostAsync(normalized.Invoice, cancellationToken);
            var failedRows = await _db.Set<SyncFailedItem>()
                .Where(f => f.OrgId == orgId && f.IdempotencyKey == key && f.Status == SyncFailureStatuses.Failed)
                .ToListAsync(cancellationToken);
            if (failedRows.Count > 0)
            {
                var now = _clock.UtcNow;
                foreach (var row in failedRows)
                {
                    row.Attempts += 1;
                    row.LastAttemptAt = now;
                    row.Status = SyncFailureStatuses.Resolved;
                    row.UpdatedAt = now;
                }
                await _db.SaveChangesAsync(cancellationToken);
            }

            if (ownedTransaction is not null)
            {
                await ownedTransaction.CommitAsync(cancellationToken);
                await ownedTransaction.DisposeAsync();
                ownedTransaction = null;
            }
            else if (savepoint is not null)
            {
                await ambient!.ReleaseSavepointAsync(savepoint, cancellationToken);
            }

            return new SyncPushItemResult(
                index, key,
                posted.AlreadyExisted ? "replayed" : "accepted",
                posted.InvoiceId, posted.DocumentNumber, posted.AlreadyExisted,
                posted.FlaggedForReview, posted.ReviewReasons,
                null, null);
        }
        catch (DomainException ex)
        {
            if (ownedTransaction is not null)
            {
                await ownedTransaction.RollbackAsync(CancellationToken.None);
                await ownedTransaction.DisposeAsync();
                ownedTransaction = null;
            }
            else
            {
                await RollBackStructureAsync(ambient, savepoint, cancellationToken);
            }
            _db.ChangeTracker.Clear();
            return await FailureResultAsync(index, key, deviceId, normalized, ex.Code, ex.Message, ex.Details, cancellationToken);
        }
        catch (DbUpdateException)
        {
            if (ownedTransaction is not null)
            {
                await ownedTransaction.RollbackAsync(CancellationToken.None);
                await ownedTransaction.DisposeAsync();
                ownedTransaction = null;
            }
            else
            {
                await RollBackStructureAsync(ambient, savepoint, cancellationToken);
            }
            _db.ChangeTracker.Clear();
            return await FailureResultAsync(index, key, deviceId, normalized, ErrorCodes.Conflict, "The item could not be persisted because it conflicts with existing data.", null, cancellationToken);
        }
        finally
        {
            if (ownedTransaction is not null)
            {
                try { await ownedTransaction.RollbackAsync(cancellationToken); } catch { /* transaction already completed */ }
                await ownedTransaction.DisposeAsync();
            }
        }
    }

    private static async Task RollBackStructureAsync(IDbContextTransaction? ambient, string? savepoint, CancellationToken cancellationToken)
    {
        if (ambient is not null && savepoint is not null)
        {
            await ambient.RollbackToSavepointAsync(savepoint, cancellationToken);
            await ambient.ReleaseSavepointAsync(savepoint, cancellationToken);
        }
    }

    private async Task<SyncPushItemResult> FailureResultAsync(
        int index,
        string idempotencyKey,
        Guid? deviceId,
        OfflineSaleSyncItem? item,
        string errorCode,
        string errorMessage,
        IReadOnlyDictionary<string, object?>? details,
        CancellationToken cancellationToken)
    {
        if (idempotencyKey.Length > 0 && idempotencyKey.Length <= 100)
        {
            var orgId = RequireOrgId();
            IDbContextTransaction? owned = null;
            try
            {
                if (_db.Database.CurrentTransaction is null)
                {
                    owned = await _db.Database.BeginTransactionAsync(cancellationToken);
                    await _tenantSetter.SetTenantAsync(orgId, item?.Invoice?.BranchId ?? _currentUser.BranchId, cancellationToken);
                }
                var now = _clock.UtcNow;
                var existing = await _db.Set<SyncFailedItem>()
                    .Where(f => f.OrgId == orgId && f.IdempotencyKey == idempotencyKey)
                    .OrderByDescending(f => f.UpdatedAt)
                    .FirstOrDefaultAsync(cancellationToken);
                if (existing is null)
                {
                    existing = new SyncFailedItem
                    {
                        OrgId = orgId,
                        IdempotencyKey = idempotencyKey,
                        CreatedAt = now
                    };
                    _db.Set<SyncFailedItem>().Add(existing);
                }
                existing.BranchId = item?.Invoice?.BranchId ?? _currentUser.BranchId;
                existing.DeviceId = deviceId ?? item?.Invoice?.DeviceId;
                existing.PayloadJson = item is null ? "{}" : JsonSerializer.Serialize(item, JsonOptions);
                existing.ErrorCode = errorCode.Length > 60 ? errorCode[..60] : errorCode;
                existing.ErrorMessage = errorMessage.Length > 1000 ? errorMessage[..1000] : errorMessage;
                existing.ErrorDetailsJson = details is null ? null : JsonSerializer.Serialize(details, JsonOptions);
                existing.Attempts += 1;
                existing.Status = SyncFailureStatuses.Failed;
                existing.LastAttemptAt = now;
                existing.UpdatedAt = now;
                await _db.SaveChangesAsync(cancellationToken);
                if (owned is not null) await owned.CommitAsync(cancellationToken);
            }
            finally
            {
                if (owned is not null) await owned.DisposeAsync();
            }
        }
        return new SyncPushItemResult(index, idempotencyKey, "failed", null, null, false, false, Array.Empty<string>(), errorCode, errorMessage);
    }

    private Guid RequireOrgId() => _currentUser.OrgId ?? throw new DomainException(ErrorCodes.Unauthenticated, "Authentication is required.", 401);

    private void Require(string permission)
    {
        if (!_currentUser.IsAuthenticated) throw new DomainException(ErrorCodes.Unauthenticated, "Authentication is required.", 401);
        if (!_currentUser.HasPermission(permission)) throw DomainException.Forbidden();
    }

    private void RequireAny(params string[] permissions)
    {
        if (!_currentUser.IsAuthenticated) throw new DomainException(ErrorCodes.Unauthenticated, "Authentication is required.", 401);
        if (!permissions.Any(_currentUser.HasPermission)) throw DomainException.Forbidden();
    }

    private sealed record ChangeEntry(
        DateTimeOffset UpdatedAt,
        Guid Id,
        CatalogProductChange? Product,
        CatalogCategoryChange? Category,
        WarehouseChange? Warehouse);
}
