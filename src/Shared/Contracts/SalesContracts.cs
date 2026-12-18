using Ims.Shared.Events;

namespace Ims.Shared.Contracts;

public sealed record InvoiceLineInput(
    Guid? ProductId,
    string Description,
    decimal Quantity,
    decimal UnitPrice,
    decimal DiscountAmount,
    decimal VatRate,
    string? UnitName = null,
    string? Sku = null);

public sealed record PaymentInput(
    string Method,
    decimal Amount,
    string? Reference = null);

public sealed record PostInvoiceInput(
    Guid? BranchId,
    string? Series,
    string? DocumentNumber,
    DateTimeOffset? OccurredAtUtc,
    Guid? CustomerId,
    Guid? WarehouseId,
    IReadOnlyList<InvoiceLineInput> Lines,
    IReadOnlyList<PaymentInput> Payments,
    string? Notes,
    string? IdempotencyKey,
    string Source,
    Guid? DeviceId,
    bool AllowOversell,
    bool PreferInclusivePricing,
    Guid? NumberBlockId = null,
    bool PriceOverrideAuthorized = false);

public sealed record PostedInvoiceResult(
    Guid InvoiceId,
    string DocumentNumber,
    string Series,
    string FiscalYear,
    DateTimeOffset PostedAtUtc,
    decimal TaxableAmount,
    decimal VatAmount,
    decimal TotalAmount,
    decimal PaidAmount,
    string InvoiceHash,
    string PrevHash,
    bool FlaggedForReview,
    IReadOnlyList<string> ReviewReasons,
    bool AlreadyExisted = false);

public sealed record InvoicePostedPaymentLine(string Method, decimal Amount);

public sealed record InvoicePostedEvent(
    Guid OrgId,
    Guid BranchId,
    Guid InvoiceId,
    string DocumentNumber,
    DateTimeOffset PostedAtUtc,
    decimal TaxableAmount,
    decimal VatAmount,
    decimal TotalAmount,
    decimal PaidAmount,
    IReadOnlyList<InvoicePostedPaymentLine> Payments,
    DateTimeOffset OccurredAtUtc) : IDomainEvent;

public sealed record CreditNoteLineInput(
    Guid? OriginalInvoiceLineId,
    Guid? ProductId,
    string Description,
    decimal Quantity,
    decimal UnitPrice,
    decimal DiscountAmount,
    decimal VatRate);

public sealed record PostCreditNoteInput(
    Guid InvoiceId,
    DateTimeOffset? OccurredAtUtc,
    IReadOnlyList<CreditNoteLineInput> Lines,
    string Reason,
    string? IdempotencyKey,
    bool Restock);

public sealed record PostedCreditNoteResult(
    Guid CreditNoteId,
    string DocumentNumber,
    Guid InvoiceId,
    decimal TaxableAmount,
    decimal VatAmount,
    decimal TotalAmount,
    bool FlaggedForReview);

public sealed record CreditNotePostedEvent(
    Guid OrgId,
    Guid BranchId,
    Guid CreditNoteId,
    Guid InvoiceId,
    string DocumentNumber,
    DateTimeOffset PostedAtUtc,
    decimal TaxableAmount,
    decimal VatAmount,
    decimal TotalAmount,
    DateTimeOffset OccurredAtUtc) : IDomainEvent;

public sealed record AllocatedInvoiceNumber(
    Guid BranchId,
    string Series,
    string FiscalYear,
    long Sequence,
    string DocumentNumber);

public sealed record AllocateNumberBlockInput(
    Guid? BranchId,
    string? Series,
    int Count,
    int TtlHours = 24);

public sealed record ReservedNumberBlock(
    Guid BlockId,
    Guid BranchId,
    string Series,
    string FiscalYear,
    long StartSequence,
    long EndSequence,
    IReadOnlyList<string> Numbers,
    DateTimeOffset ExpiresAtUtc);

public interface IInvoiceNumberService
{
    Task<AllocatedInvoiceNumber> AllocateNextAsync(string? series, Guid? branchId, DateTimeOffset occurredAtUtc, CancellationToken cancellationToken = default);
    Task<ReservedNumberBlock> ReserveBlockAsync(AllocateNumberBlockInput input, CancellationToken cancellationToken = default);
    Task CancelExpiredBlocksAsync(CancellationToken cancellationToken = default);
    Task ValidateOfflineNumberAsync(Guid branchId, string series, string fiscalYear, string documentNumber, Guid? blockId, CancellationToken cancellationToken = default);
}

public interface IInvoicePostingService
{
    Task<PostedInvoiceResult> PostAsync(PostInvoiceInput input, CancellationToken cancellationToken = default);
    Task<PostedCreditNoteResult> PostCreditNoteAsync(PostCreditNoteInput input, CancellationToken cancellationToken = default);
    /// <summary>Voids a posted invoice by issuing a credit note for all remaining creditable lines (immutability: the original invoice is never modified).</summary>
    Task<PostedCreditNoteResult> VoidAsync(Guid invoiceId, string? reason, string? idempotencyKey, CancellationToken cancellationToken = default);
}

public sealed record ChainVerificationIssue(
    Guid InvoiceId,
    string DocumentNumber,
    int ChainSequence,
    string Reason,
    string ExpectedValue,
    string ActualValue);

public sealed record ChainVerificationResult(
    Guid BranchId,
    string Series,
    string FiscalYear,
    int CheckedCount,
    bool IsValid,
    ChainVerificationIssue? FirstBrokenRow);

public interface IInvoiceChainVerifier
{
    Task<ChainVerificationResult> VerifyAsync(Guid branchId, string series, string fiscalYear, CancellationToken cancellationToken = default);
}
