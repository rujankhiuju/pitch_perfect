using Ims.Shared.Contracts;

namespace Ims.Modules.Sync;

public sealed record OfflineSaleSyncItem(
    string IdempotencyKey,
    PostInvoiceInput Invoice);

public sealed record SyncPushRequest(
    Guid? DeviceId,
    IReadOnlyList<OfflineSaleSyncItem> Items);

public sealed record SyncPushItemResult(
    int Index,
    string IdempotencyKey,
    string Status,
    Guid? InvoiceId,
    string? DocumentNumber,
    bool AlreadyExisted,
    bool FlaggedForReview,
    IReadOnlyList<string> ReviewReasons,
    string? ErrorCode,
    string? ErrorMessage);

public sealed record SyncPushResponse(
    IReadOnlyList<SyncPushItemResult> Results,
    int AcceptedCount,
    int ReplayedCount,
    int FailedCount);

public sealed record SyncFailedItemDto(
    Guid Id,
    Guid? BranchId,
    Guid? DeviceId,
    string IdempotencyKey,
    string PayloadJson,
    string ErrorCode,
    string ErrorMessage,
    string? ErrorDetailsJson,
    int Attempts,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? LastAttemptAt);

public sealed record PagedSyncFailedItemsDto(
    IReadOnlyList<SyncFailedItemDto> Items,
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages);

public sealed record SyncPullRequest(
    string? Cursor = null,
    DateTimeOffset? SinceUtc = null,
    int Limit = 100);

public sealed record SyncPullResponse(
    StoreSnapshot Store,
    IReadOnlyList<CatalogProductChange> Products,
    IReadOnlyList<CatalogCategoryChange> Categories,
    IReadOnlyList<WarehouseChange> Warehouses,
    string? NextCursor,
    bool HasMore,
    DateTimeOffset ServerTimeUtc);
