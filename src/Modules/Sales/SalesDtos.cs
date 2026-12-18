using Ims.Shared.Contracts;

namespace Ims.Modules.Sales;

public sealed record InvoiceLineDto(
    Guid Id,
    int LineNumber,
    Guid? ProductId,
    string? Sku,
    string Description,
    string? UnitName,
    decimal Quantity,
    decimal UnitPrice,
    decimal DiscountAmount,
    decimal VatRate,
    decimal GrossAmount,
    decimal TaxableAmount,
    decimal VatAmount,
    decimal LineTotal);

public sealed record PaymentDto(int Sequence, string Method, decimal Amount, string? Reference);

public sealed record CreditNoteDto(
    Guid Id,
    string DocumentNumber,
    string Series,
    string FiscalYear,
    Guid InvoiceId,
    string Reason,
    decimal TaxableAmount,
    decimal VatAmount,
    decimal TotalAmount,
    bool Restock,
    DateTimeOffset OccurredAtUtc,
    DateTimeOffset PostedAtUtc);

public sealed record InvoiceSummaryDto(
    Guid Id,
    string DocumentNumber,
    string Series,
    string FiscalYear,
    Guid BranchId,
    string Source,
    string Status,
    DateTimeOffset OccurredAtUtc,
    DateTimeOffset PostedAtUtc,
    string BsDate,
    Guid? CustomerId,
    decimal TaxableAmount,
    decimal VatAmount,
    decimal TotalAmount,
    decimal PaidAmount,
    decimal ChangeDue,
    bool FlaggedForReview,
    IReadOnlyList<string> ReviewReasons,
    string InvoiceHash);

public sealed record InvoiceDetailDto(
    Guid Id,
    string DocumentNumber,
    string Series,
    string FiscalYear,
    long Sequence,
    int ChainSequence,
    Guid BranchId,
    Guid WarehouseId,
    string Source,
    string Status,
    DateTimeOffset OccurredAtUtc,
    DateTimeOffset PostedAtUtc,
    string BsDate,
    Guid? CustomerId,
    Guid? CashierUserId,
    Guid? DeviceId,
    bool PricesVatInclusive,
    decimal TaxableAmount,
    decimal VatAmount,
    decimal TotalAmount,
    decimal PaidAmount,
    decimal ChangeDue,
    string? Notes,
    bool FlaggedForReview,
    IReadOnlyList<string> ReviewReasons,
    string PrevHash,
    string InvoiceHash,
    StoreIdentity Store,
    IReadOnlyList<InvoiceLineDto> Lines,
    IReadOnlyList<PaymentDto> Payments,
    IReadOnlyList<CreditNoteDto> CreditNotes);

public sealed record ReceiptDto(
    Guid InvoiceId,
    string DocumentNumber,
    string Series,
    string FiscalYear,
    DateTimeOffset OccurredAtUtc,
    DateTimeOffset PostedAtUtc,
    string BsDate,
    string Source,
    StoreIdentity Store,
    int ReceiptWidthMm,
    bool PricesVatInclusive,
    decimal TaxableAmount,
    decimal VatAmount,
    decimal TotalAmount,
    decimal PaidAmount,
    decimal ChangeDue,
    string InvoiceHash,
    bool IdentityIsSnapshot,
    IReadOnlyList<InvoiceLineDto> Lines,
    IReadOnlyList<PaymentDto> Payments);

public sealed record PagedInvoicesDto(IReadOnlyList<InvoiceSummaryDto> Items, int Page, int PageSize, int TotalCount, int TotalPages);

public sealed record CustomerDto(Guid Id, string Name, string? Phone, decimal CreditLimit, bool IsActive);
public sealed record UpsertCustomerRequest(string Name, string? Phone, decimal CreditLimit, bool IsActive = true);
