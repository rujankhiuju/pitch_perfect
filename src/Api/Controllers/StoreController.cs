using Ims.Shared.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ims.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1")]
public sealed class StoreController : ControllerBase
{
    private readonly IStoreSettingsProvider _settings;
    private readonly IBranchDirectory _branches;

    public StoreController(IStoreSettingsProvider settings, IBranchDirectory branches)
    {
        _settings = settings;
        _branches = branches;
    }

    [HttpGet("store")]
    public async Task<ActionResult<StoreSnapshot>> GetStore(CancellationToken cancellationToken) =>
        Ok(await _settings.GetSnapshotAsync(cancellationToken));

    [HttpGet("branches")]
    public async Task<ActionResult<IReadOnlyList<BranchInfo>>> ListBranches([FromQuery] bool includeInactive = false, CancellationToken cancellationToken = default) =>
        Ok(await _branches.ListAsync(includeInactive, cancellationToken));
}

[ApiController]
[Route("api/v1")]
public sealed class HealthController : ControllerBase
{
    [HttpGet("health")]
    [AllowAnonymous]
    public IActionResult Health() => Ok(new { status = "ok", timeUtc = DateTimeOffset.UtcNow });
}
