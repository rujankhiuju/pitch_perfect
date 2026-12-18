namespace Ims.Modules.Purchase;

public sealed record SupplierDto(Guid Id, string Name, string? Phone, string? Email, string? Address, string? Pan, bool IsActive);

public sealed record UpsertSupplierRequest(string Name, string? Phone, string? Email, string? Address, string? Pan, bool IsActive = true);

public sealed record PurchaseBillLineDto(
    Guid Id,
    int LineNumber,
    Guid ProductId,
    string Description,
    decimal Quantity,
    decimal UnitCost,
    decimal DiscountAmount,
    decimal VatRate,
    decimal TaxableAmount,
    decimal VatAmount,
    decimal LineTotal);

public sealed record PurchaseBillPaymentDto(int Sequence, string Method, decimal Amount, string? Reference);

public sealed record PurchaseBillSummaryDto(
    Guid Id,
    string DocumentNumber,
    string Series,
    string FiscalYear,
    Guid BranchId,
    Guid? SupplierId,
    string? SupplierInvoiceNumber,
    DateTimeOffset OccurredAtUtc,
    DateTimeOffset PostedAtUtc,
    string BsDate,
    decimal TaxableAmount,
    decimal VatAmount,
    decimal TotalAmount,
    decimal PaidAmount);

public sealed record PurchaseBillDetailDto(
    Guid Id,
    string DocumentNumber,
    string Series,
    string FiscalYear,
    Guid BranchId,
    Guid WarehouseId,
    Guid? SupplierId,
    string? SupplierInvoiceNumber,
    DateTimeOffset OccurredAtUtc,
    DateTimeOffset PostedAtUtc,
    string BsDate,
    string Status,
    decimal TaxableAmount,
    decimal VatAmount,
    decimal TotalAmount,
    decimal PaidAmount,
    string? Notes,
    IReadOnlyList<PurchaseBillLineDto> Lines,
    IReadOnlyList<PurchaseBillPaymentDto> Payments);

public sealed record PagedPurchaseBillsDto(IReadOnlyList<PurchaseBillSummaryDto> Items, int Page, int PageSize, int TotalCount, int TotalPages);
