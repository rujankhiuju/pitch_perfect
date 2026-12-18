using Ims.Shared.Events;

namespace Ims.Shared.Contracts;

public sealed record PurchaseBillLineInput(
    Guid ProductId,
    string Description,
    decimal Quantity,
    decimal UnitCost,
    decimal VatRate,
    decimal DiscountAmount = 0m);

public sealed record PostPurchaseBillInput(
    Guid? BranchId,
    string? Series,
    Guid? SupplierId,
    string? SupplierInvoiceNumber,
    DateTimeOffset? OccurredAtUtc,
    Guid? WarehouseId,
    IReadOnlyList<PurchaseBillLineInput> Lines,
    IReadOnlyList<PaymentInput> Payments,
    string? Notes,
    string? IdempotencyKey);

public sealed record PostedPurchaseBillResult(
    Guid BillId,
    string DocumentNumber,
    string Series,
    string FiscalYear,
    decimal TaxableAmount,
    decimal VatAmount,
    decimal TotalAmount,
    DateTimeOffset PostedAtUtc,
    bool AlreadyExisted = false);

public sealed record PurchaseBillPostedEvent(
    Guid OrgId,
    Guid BranchId,
    Guid BillId,
    string DocumentNumber,
    DateTimeOffset PostedAtUtc,
    decimal TaxableAmount,
    decimal VatAmount,
    decimal TotalAmount,
    decimal PaidAmount,
    IReadOnlyList<InvoicePostedPaymentLine> Payments,
    DateTimeOffset OccurredAtUtc) : IDomainEvent;

public interface IPurchaseBillService
{
    Task<PostedPurchaseBillResult> PostAsync(PostPurchaseBillInput input, CancellationToken cancellationToken = default);
}
