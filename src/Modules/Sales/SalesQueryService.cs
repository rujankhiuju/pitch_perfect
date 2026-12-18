using System.Text.Json;
using Ims.Shared.Contracts;
using Ims.Shared.Errors;
using Ims.Shared.Money;
using Ims.Shared.Pagination;
using Ims.Shared.Security;
using Microsoft.EntityFrameworkCore;

namespace Ims.Modules.Sales;

public sealed class SalesQueryService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly DbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IStoreSettingsProvider _settings;

    public SalesQueryService(DbContext db, ICurrentUser currentUser, IStoreSettingsProvider settings)
    {
        _db = db;
        _currentUser = currentUser;
        _settings = settings;
    }

    public async Task<PagedInvoicesDto> ListInvoicesAsync(
        PageRequest page,
        string? search,
        DateTimeOffset? fromUtc,
        DateTimeOffset? toUtc,
        bool? flaggedOnly,
        string? source,
        CancellationToken cancellationToken = default)
    {
        Require(Permissions.SalesRead);
        var query = ScopedInvoices();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(i => i.DocumentNumber.ToLower().Contains(term) || (i.Notes != null && i.Notes.ToLower().Contains(term)));
        }
        if (fromUtc.HasValue) query = query.Where(i => i.OccurredAtUtc >= fromUtc.Value);
        if (toUtc.HasValue) query = query.Where(i => i.OccurredAtUtc <= toUtc.Value);
        if (flaggedOnly == true) query = query.Where(i => i.FlaggedForReview);
        if (!string.IsNullOrWhiteSpace(source)) query = query.Where(i => i.Source == source.Trim().ToLower());

        var total = await query.CountAsync(cancellationToken);
        var descending = page.Sort?.StartsWith("-", StringComparison.Ordinal) != false;
        var key = (page.Sort ?? "-occurredat").TrimStart('-').ToLowerInvariant();
        query = key switch
        {
            "totalamount" => descending ? query.OrderByDescending(i => i.TotalAmount) : query.OrderBy(i => i.TotalAmount),
            "postedat" => descending ? query.OrderByDescending(i => i.PostedAtUtc) : query.OrderBy(i => i.PostedAtUtc),
            "documentnumber" => descending ? query.OrderByDescending(i => i.DocumentNumber) : query.OrderBy(i => i.DocumentNumber),
            _ => descending ? query.OrderByDescending(i => i.OccurredAtUtc).ThenByDescending(i => i.PostedAtUtc) : query.OrderBy(i => i.OccurredAtUtc).ThenBy(i => i.PostedAtUtc)
        };

        var rows = await query.Skip(page.Skip).Take(page.NormalizedPageSize).ToListAsync(cancellationToken);
        var items = rows.Select(ToSummary).ToList();
        return new PagedInvoicesDto(items, page.NormalizedPage, page.NormalizedPageSize, total, (int)Math.Ceiling(total / (double)page.NormalizedPageSize));
    }

    public async Task<InvoiceDetailDto> GetInvoiceAsync(Guid id, CancellationToken cancellationToken = default)
    {
        Require(Permissions.SalesRead);
        var invoice = await ScopedInvoices().SingleOrDefaultAsync(i => i.Id == id, cancellationToken)
                      ?? throw DomainException.NotFound("Invoice", id);
        var lines = await _db.Set<InvoiceLine>().AsNoTracking().Where(l => l.InvoiceId == id).OrderBy(l => l.LineNumber).ToListAsync(cancellationToken);
        var payments = await _db.Set<Payment>().AsNoTracking().Where(p => p.InvoiceId == id).OrderBy(p => p.Sequence).ToListAsync(cancellationToken);
        var creditNotes = await _db.Set<CreditNote>().AsNoTracking().Where(c => c.InvoiceId == id).OrderByDescending(c => c.PostedAtUtc).ToListAsync(cancellationToken);
        var store = JsonSerializer.Deserialize<StoreIdentity>(invoice.StoreSnapshotJson, JsonOptions) ?? throw new DomainException(ErrorCodes.InvalidState, "Invoice store snapshot is invalid.", 500);
        return new InvoiceDetailDto(
            invoice.Id, invoice.DocumentNumber, invoice.Series, invoice.FiscalYear, invoice.Sequence, invoice.ChainSequence,
            invoice.BranchId, invoice.WarehouseId, invoice.Source, invoice.Status, invoice.OccurredAtUtc, invoice.PostedAtUtc, invoice.BsDate,
            invoice.CustomerId, invoice.CashierUserId, invoice.DeviceId, invoice.PricesVatInclusive,
            invoice.TaxableAmount, invoice.VatAmount, invoice.TotalAmount, invoice.PaidAmount, invoice.ChangeDue, invoice.Notes,
            invoice.FlaggedForReview, invoice.ReviewReasons.ToList(), invoice.PrevHash, invoice.InvoiceHash, store,
            lines.Select(ToLineDto).ToList(), payments.Select(p => new PaymentDto(p.Sequence, p.Method, p.Amount, p.Reference)).ToList(),
            creditNotes.Select(c => new CreditNoteDto(c.Id, c.DocumentNumber, c.Series, c.FiscalYear, c.InvoiceId, c.Reason, c.TaxableAmount, c.VatAmount, c.TotalAmount, c.Restock, c.OccurredAtUtc, c.PostedAtUtc)).ToList());
    }

    public async Task<ReceiptDto> GetReceiptAsync(Guid id, CancellationToken cancellationToken = default)
    {
        Require(Permissions.SalesRead);
        var invoice = await ScopedInvoices().SingleOrDefaultAsync(i => i.Id == id, cancellationToken)
                      ?? throw DomainException.NotFound("Invoice", id);
        var lines = await _db.Set<InvoiceLine>().AsNoTracking().Where(l => l.InvoiceId == id).OrderBy(l => l.LineNumber).ToListAsync(cancellationToken);
        var payments = await _db.Set<Payment>().AsNoTracking().Where(p => p.InvoiceId == id).OrderBy(p => p.Sequence).ToListAsync(cancellationToken);
        var snapshot = await _settings.GetSnapshotAsync(cancellationToken);
        var store = JsonSerializer.Deserialize<StoreIdentity>(invoice.StoreSnapshotJson, JsonOptions) ?? throw new DomainException(ErrorCodes.InvalidState, "Invoice store snapshot is invalid.", 500);
        return new ReceiptDto(
            invoice.Id, invoice.DocumentNumber, invoice.Series, invoice.FiscalYear, invoice.OccurredAtUtc, invoice.PostedAtUtc, invoice.BsDate,
            invoice.Source, store, snapshot.Preferences.ReceiptWidthMm, invoice.PricesVatInclusive,
            invoice.TaxableAmount, invoice.VatAmount, invoice.TotalAmount, invoice.PaidAmount, invoice.ChangeDue, invoice.InvoiceHash,
            IdentityIsSnapshot: true,
            lines.Select(ToLineDto).ToList(),
            payments.Select(p => new PaymentDto(p.Sequence, p.Method, p.Amount, p.Reference)).ToList());
    }

    public async Task<IReadOnlyList<CustomerDto>> ListCustomersAsync(CancellationToken cancellationToken = default)
    {
        Require(Permissions.SalesRead);
        return await _db.Set<Customer>().AsNoTracking().OrderBy(c => c.Name)
            .Select(c => new CustomerDto(c.Id, c.Name, c.Phone, c.CreditLimit, c.IsActive)).ToListAsync(cancellationToken);
    }

    public async Task<CustomerDto> CreateCustomerAsync(UpsertCustomerRequest request, CancellationToken cancellationToken = default)
    {
        Require(Permissions.SalesSell);
        var (name, phone) = ValidateCustomer(request);
        var orgId = _currentUser.OrgId!.Value;
        var customer = new Customer
        {
            OrgId = orgId,
            Name = name,
            Phone = phone,
            CreditLimit = request.CreditLimit,
            IsActive = request.IsActive,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        _db.Set<Customer>().Add(customer);
        await _db.SaveChangesAsync(cancellationToken);
        return new CustomerDto(customer.Id, customer.Name, customer.Phone, customer.CreditLimit, customer.IsActive);
    }

    public async Task<CustomerDto> UpdateCustomerAsync(Guid id, UpsertCustomerRequest request, CancellationToken cancellationToken = default)
    {
        Require(Permissions.SalesSell);
        var (name, phone) = ValidateCustomer(request);
        var customer = await _db.Set<Customer>().SingleOrDefaultAsync(c => c.Id == id, cancellationToken)
                       ?? throw DomainException.NotFound("Customer", id);
        customer.Name = name;
        customer.Phone = phone;
        customer.CreditLimit = request.CreditLimit;
        customer.IsActive = request.IsActive;
        customer.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(cancellationToken);
        return new CustomerDto(customer.Id, customer.Name, customer.Phone, customer.CreditLimit, customer.IsActive);
    }

    private static (string Name, string? Phone) ValidateCustomer(UpsertCustomerRequest request)
    {
        if (request is null) throw DomainException.Validation("Customer body is required.");
        var name = (request.Name ?? string.Empty).Trim();
        if (name.Length is < 1 or > 200) throw DomainException.Validation("Customer name must be 1-200 characters.");
        if (request.CreditLimit < 0m || request.CreditLimit > MoneyMath.MaxMoney || request.CreditLimit != MoneyMath.RoundMoney(request.CreditLimit))
            throw DomainException.Validation("Credit limit must be a non-negative amount with at most 2 decimal places.");
        var phone = string.IsNullOrWhiteSpace(request.Phone) ? null : request.Phone.Trim();
        if (phone is { Length: > 40 }) throw DomainException.Validation("Phone must be at most 40 characters.");
        return (name, phone);
    }

    private IQueryable<Invoice> ScopedInvoices()
    {
        var query = _db.Set<Invoice>().AsNoTracking();
        if (_currentUser.BranchId.HasValue && !_currentUser.HasPermission(Permissions.AdminManage))
            query = query.Where(i => i.BranchId == _currentUser.BranchId.Value);
        return query;
    }

    private static InvoiceSummaryDto ToSummary(Invoice i) => new(
        i.Id, i.DocumentNumber, i.Series, i.FiscalYear, i.BranchId, i.Source, i.Status, i.OccurredAtUtc, i.PostedAtUtc, i.BsDate,
        i.CustomerId, i.TaxableAmount, i.VatAmount, i.TotalAmount, i.PaidAmount, i.ChangeDue, i.FlaggedForReview, i.ReviewReasons.ToList(), i.InvoiceHash);

    private static InvoiceLineDto ToLineDto(InvoiceLine l) => new(
        l.Id, l.LineNumber, l.ProductId, l.Sku, l.Description, l.UnitName, l.Quantity, l.UnitPrice, l.DiscountAmount, l.VatRate,
        l.GrossAmount, l.TaxableAmount, l.VatAmount, l.LineTotal);

    private void Require(string permission)
    {
        if (!_currentUser.IsAuthenticated) throw new DomainException(ErrorCodes.Unauthenticated, "Authentication is required.", 401);
        if (!_currentUser.HasPermission(permission)) throw DomainException.Forbidden();
    }
}
