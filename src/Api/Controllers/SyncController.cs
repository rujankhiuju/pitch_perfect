using Ims.Modules.Sync;
using Ims.Shared.Contracts;
using Ims.Shared.Pagination;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Ims.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/sync")]
[EnableRateLimiting("sync")]
public sealed class SyncController : ControllerBase
{
    private readonly SyncService _sync;

    public SyncController(SyncService sync) => _sync = sync;

    [HttpPost("number-blocks")]
    public async Task<ActionResult<ReservedNumberBlock>> ReserveBlock([FromBody] AllocateNumberBlockInput request, CancellationToken cancellationToken) =>
        Ok(await _sync.ReserveNumberBlockAsync(request, cancellationToken));

    [HttpPost("number-blocks/cancel-expired")]
    public async Task<IActionResult> CancelExpired(CancellationToken cancellationToken)
    {
        await _sync.CancelExpiredBlocksAsync(cancellationToken);
        return NoContent();
    }

    [HttpPost("push")]
    public async Task<ActionResult<SyncPushResponse>> Push([FromBody] SyncPushRequest request, CancellationToken cancellationToken) =>
        Ok(await _sync.PushAsync(request, cancellationToken));

    [HttpPost("pull")]
    public async Task<ActionResult<SyncPullResponse>> PullPost([FromBody] SyncPullRequest request, CancellationToken cancellationToken) =>
        Ok(await _sync.PullAsync(request, cancellationToken));

    [HttpGet("pull")]
    public async Task<ActionResult<SyncPullResponse>> Pull(
        [FromQuery] string? cursor = null,
        [FromQuery] DateTimeOffset? sinceUtc = null,
        [FromQuery] int limit = 100,
        CancellationToken cancellationToken = default) =>
        Ok(await _sync.PullAsync(new SyncPullRequest(cursor, sinceUtc, limit), cancellationToken));

    [HttpGet("failures")]
    public async Task<ActionResult<PagedSyncFailedItemsDto>> ListFailures(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] bool includeResolved = false,
        CancellationToken cancellationToken = default) =>
        Ok(await _sync.ListFailedAsync(new PageRequest(page, pageSize), includeResolved, cancellationToken));

    [HttpPost("failures/{id:guid}/retry")]
    public async Task<ActionResult<SyncPushItemResult>> RetryFailed(Guid id, [FromBody] OfflineSaleSyncItem? corrected, CancellationToken cancellationToken) =>
        Ok(await _sync.RetryFailedAsync(id, corrected, cancellationToken));
}
