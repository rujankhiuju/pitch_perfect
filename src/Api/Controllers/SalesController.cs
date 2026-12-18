using Ims.Api.Infrastructure;
using Ims.Modules.Identity;
using Ims.Modules.Sales;
using Ims.Shared.Contracts;
using Ims.Shared.Errors;
using Ims.Shared.Pagination;
using Ims.Shared.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Ims.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1")]
public sealed class SalesController : ControllerBase
{
    private readonly IInvoicePostingService _invoices;
    private readonly IInvoiceChainVerifier _verifier;
    private readonly SalesQueryService _query;
    private readonly IReauthService _reauth;

    public SalesController(IInvoicePostingService invoices, IInvoiceChainVerifier verifier, SalesQueryService query, IReauthService reauth)
    {
        _invoices = invoices;
        _verifier = verifier;
        _query = query;
        _reauth = reauth;
    }

    [HttpPost("invoices")]
    public async Task<ActionResult<PostedInvoiceResult>> PostInvoice([FromBody] PostInvoiceInput request, CancellationToken cancellationToken)
    {
        if (request?.PriceOverrideAuthorized == true)
            await _reauth.RequireAsync("price_override", cancellationToken);
        var result = await _invoices.PostAsync(request!, cancellationToken);
        return Created($"/api/v1/invoices/{result.InvoiceId}", result);
    }

    [HttpGet("invoices")]
    public async Task<ActionResult<PagedInvoicesDto>> ListInvoices(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? sort = null,
        [FromQuery] string? search = null,
        [FromQuery] DateTimeOffset? fromUtc = null,
        [FromQuery] DateTimeOffset? toUtc = null,
        [FromQuery] bool? flaggedOnly = null,
        [FromQuery] string? source = null,
        CancellationToken cancellationToken = default) =>
        Ok(await _query.ListInvoicesAsync(new PageRequest(page, pageSize, sort, search), search, fromUtc, toUtc, flaggedOnly, source, cancellationToken));

    [HttpGet("invoices/{id:guid}")]
    public async Task<ActionResult<InvoiceDetailDto>> GetInvoice(Guid id, CancellationToken cancellationToken) =>
        Ok(await _query.GetInvoiceAsync(id, cancellationToken));

    [HttpGet("invoices/{id:guid}/receipt")]
    public async Task<ActionResult<ReceiptDto>> GetReceipt(Guid id, CancellationToken cancellationToken) =>
        Ok(await _query.GetReceiptAsync(id, cancellationToken));

    [HttpPost("invoices/{id:guid}/void")]
    [EnableRateLimiting("pin")]
    public async Task<ActionResult<PostedCreditNoteResult>> VoidInvoice(Guid id, [FromBody] VoidInvoiceRequest? request, CancellationToken cancellationToken)
    {
        await _reauth.RequireAsync("void", cancellationToken);
        return Ok(await _invoices.VoidAsync(id, request?.Reason, request?.IdempotencyKey, cancellationToken));
    }

    [HttpPost("credit-notes")]
    [EnableRateLimiting("pin")]
    public async Task<ActionResult<PostedCreditNoteResult>> PostCreditNote([FromBody] PostCreditNoteInput request, CancellationToken cancellationToken)
    {
        await _reauth.RequireAsync("refund", cancellationToken);
        var result = await _invoices.PostCreditNoteAsync(request, cancellationToken);
        return Created($"/api/v1/credit-notes/{result.CreditNoteId}", result);
    }

    [HttpPost("credit-notes/{id:guid}/void")]
    public ActionResult VoidCreditNote(Guid id)
    {
        // Credit notes are immutable; corrections require issuing a new document through the relevant workflow.
        throw new DomainException(ErrorCodes.InvalidState, "Credit notes are immutable. Issue a new correcting document instead.", 409);
    }

    [HttpGet("invoice-chains/verify")]
    public async Task<ActionResult<ChainVerificationResult>> VerifyChain(
        [FromQuery] Guid branchId, [FromQuery] string series, [FromQuery] string fiscalYear, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(series) || string.IsNullOrWhiteSpace(fiscalYear))
            throw DomainException.Validation("series and fiscalYear are required.");
        return Ok(await _verifier.VerifyAsync(branchId, series.Trim().ToUpperInvariant(), fiscalYear.Trim(), cancellationToken));
    }

    [HttpGet("customers")]
    public async Task<ActionResult<IReadOnlyList<CustomerDto>>> ListCustomers(CancellationToken cancellationToken) =>
        Ok(await _query.ListCustomersAsync(cancellationToken));

    [HttpPost("customers")]
    public async Task<ActionResult<CustomerDto>> CreateCustomer([FromBody] UpsertCustomerRequest request, CancellationToken cancellationToken) =>
        Ok(await _query.CreateCustomerAsync(request, cancellationToken));

    [HttpPut("customers/{id:guid}")]
    public async Task<ActionResult<CustomerDto>> UpdateCustomer(Guid id, [FromBody] UpsertCustomerRequest request, CancellationToken cancellationToken) =>
        Ok(await _query.UpdateCustomerAsync(id, request, cancellationToken));

    public sealed record VoidInvoiceRequest(string? Reason, string? IdempotencyKey);
}
