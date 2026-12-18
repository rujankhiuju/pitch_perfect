using Ims.Api.Infrastructure;
using Ims.Modules.Accounting;
using Ims.Modules.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ims.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1")]
public sealed class SetupSettingsController : ControllerBase
{
    private readonly SetupAndSettingsService _setup;
    private readonly AccountingService _accounting;
    private readonly CbmsCredentialService _cbms;

    public SetupSettingsController(SetupAndSettingsService setup, AccountingService accounting, CbmsCredentialService cbms)
    {
        _setup = setup;
        _accounting = accounting;
        _cbms = cbms;
    }

    [HttpGet("setup")]
    public async Task<ActionResult<StoreStateDto>> GetSetupState(CancellationToken cancellationToken) =>
        Ok(await _setup.GetSetupStateAsync(cancellationToken));

    [HttpPost("setup/complete")]
    public async Task<ActionResult<StoreStateDto>> CompleteSetup([FromBody] CompleteSetupRequest request, CancellationToken cancellationToken)
    {
        var state = await _setup.CompleteSetupAsync(request, cancellationToken);
        await _accounting.EnsureSystemAccountsAsync(state.Identity.OrgId, cancellationToken);
        return Ok(state);
    }

    [HttpGet("settings")]
    public async Task<ActionResult<StoreStateDto>> GetSettings(CancellationToken cancellationToken) =>
        Ok(await _setup.GetSetupStateAsync(cancellationToken));

    [HttpPut("settings")]
    public async Task<ActionResult<StoreStateDto>> UpdateSettings([FromBody] UpdateSettingsRequest request, CancellationToken cancellationToken) =>
        Ok(await _setup.UpdateSettingsAsync(request, cancellationToken));

    [HttpGet("settings/cbms")]
    public async Task<ActionResult<CbmsCredentialStatusDto>> GetCbms(CancellationToken cancellationToken) =>
        Ok(await _cbms.GetAsync(cancellationToken));

    [HttpPut("settings/cbms")]
    public async Task<ActionResult<CbmsCredentialStatusDto>> UpdateCbms([FromBody] CbmsCredentialInput request, CancellationToken cancellationToken) =>
        Ok(await _cbms.UpsertAsync(request, cancellationToken));
}
