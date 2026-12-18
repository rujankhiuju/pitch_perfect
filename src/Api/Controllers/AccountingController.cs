using Ims.Modules.Accounting;
using Ims.Shared.Pagination;
using Ims.Shared.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ims.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1")]
public sealed class AccountingController : ControllerBase
{
    private readonly AccountingService _accounting;
    private readonly ICurrentUser _currentUser;

    public AccountingController(AccountingService accounting, ICurrentUser currentUser)
    {
        _accounting = accounting;
        _currentUser = currentUser;
    }

    [HttpPost("accounts/system")]
    public async Task<ActionResult<IReadOnlyList<AccountDto>>> EnsureSystemAccounts(CancellationToken cancellationToken)
    {
        var orgId = _currentUser.OrgId ?? throw Ims.Shared.Errors.DomainException.Forbidden();
        await _accounting.EnsureSystemAccountsAsync(orgId, cancellationToken);
        return Ok(await _accounting.ListAccountsAsync(cancellationToken));
    }

    [HttpGet("accounts")]
    public async Task<ActionResult<IReadOnlyList<AccountDto>>> ListAccounts(CancellationToken cancellationToken) =>
        Ok(await _accounting.ListAccountsAsync(cancellationToken));

    [HttpGet("journals")]
    public async Task<ActionResult<PagedJournalEntriesDto>> ListJournals(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? sort = null,
        [FromQuery] DateTimeOffset? fromUtc = null,
        [FromQuery] DateTimeOffset? toUtc = null,
        [FromQuery] string? sourceType = null,
        CancellationToken cancellationToken = default) =>
        Ok(await _accounting.ListJournalsAsync(new PageRequest(page, pageSize, sort), fromUtc, toUtc, sourceType, cancellationToken));

    [HttpGet("journals/{id:guid}")]
    public async Task<ActionResult<JournalEntryDto>> GetJournal(Guid id, CancellationToken cancellationToken) =>
        Ok(await _accounting.GetJournalAsync(id, cancellationToken));

    [HttpPost("journals")]
    public async Task<ActionResult<JournalEntryDto>> PostJournal([FromBody] PostManualJournalRequest request, CancellationToken cancellationToken) =>
        Ok(await _accounting.PostManualJournalAsync(request, cancellationToken));

    [HttpGet("trial-balance")]
    public async Task<ActionResult<TrialBalanceDto>> TrialBalance(
        [FromQuery] DateTimeOffset? fromUtc = null,
        [FromQuery] DateTimeOffset? toUtc = null,
        CancellationToken cancellationToken = default) =>
        Ok(await _accounting.GetTrialBalanceAsync(fromUtc, toUtc, cancellationToken));
}
