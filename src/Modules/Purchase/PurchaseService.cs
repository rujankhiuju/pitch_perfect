using System.Globalization;
using Ims.Shared.Contracts;
using Ims.Shared.Errors;
using Ims.Shared.Idempotency;
using Ims.Shared.Money;
using Ims.Shared.Pagination;
using Ims.Shared.Security;
using Ims.Shared.Serialization;
using Ims.Shared.Time;
using Microsoft.EntityFrameworkCore;

namespace Ims.Modules.Purchase;

public sealed class PurchaseService : IPurchaseBillService
{
    private const string PurchaseScope = "purchase.bill.post";

    private readonly DbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly IStoreSettingsProvider _settings;
    private readonly ITaxCalculator _tax;
    private readonly ICatalogLookup _catalog;
    private readonly IStockService _stock;
    private readonly INepaliCalendar _calendar;
    private readonly IInvoiceNumberService _numbers;
    private readonly IIdempotencyService _idempotency;
    private readonly IBranchDirectory _branches;

    public PurchaseService(
        DbContext db,
        ICurrentUser currentUser,
        IClock clock,
        IStoreSettingsProvider settings,
        ITaxCalculator tax,
        ICatalogLookup catalog,
        IStockService stock,
        INepaliCalendar calendar,
        IInvoiceNumberService numbers,
        IIdempotencyService idempotency,
        IBranchDirectory branches)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _settings = settings;
        _tax = tax;
        _catalog = catalog;
        _stock = stock;
        _calendar = calendar;
        _numbers = numbers;
        _idempotency = idempotency;
        _branches = branches;
    }

    public async Task<PostedPurchaseBillResult> PostAsync(PostPurchaseBillInput input, CancellationToken cancellationToken = default)
    {
        Require(Permissions.PurchaseManage);
        if (input is null) throw DomainException.Validation("Purchase bill body is required.");
        if (_db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Purchase bill posting requires an active database transaction.");
        if (input.Lines is null || input.Lines.Count == 0) throw DomainException.Validation("At least one purchase line is required.");
        if (input.Lines.Count > 500) throw DomainException.Validation("At most 500 purchase lines are allowed.");
        var paymentsInput = input.Payments ?? Array.Empty<PaymentInput>();
        if (paymentsInput.Count > 20) throw DomainException.Validation("At most 20 payment lines are allowed.");
        if (input.Notes is { Length: > 500 }) throw DomainException.Validation("Notes must be at most 500 characters.");
        if (input.SupplierInvoiceNumber is { Length: > 100 }) throw DomainException.Validation("Supplier invoice number must be at most 100 characters.");
        var idempotencyKey = string.IsNullOrWhiteSpace(input.IdempotencyKey) ? null : input.IdempotencyKey.Trim();
        if (idempotencyKey is { Length: > 100 }) throw DomainException.Validation("Idempotency key must be at most 100 characters.");

        var orgId = _currentUser.OrgId!.Value;
        var snapshot = await _settings.GetSnapshotAsync(cancellationToken);
        var branchId = input.BranchId ?? _currentUser.BranchId ?? snapshot.DefaultBranchId
            ?? throw new DomainException(ErrorCodes.ValidationFailed, "No branch is configured. Complete setup first.", 422);
        if (_currentUser.BranchId.HasValue && branchId != _currentUser.BranchId.Value && !_currentUser.HasPermission(Permissions.AdminManage))
            throw DomainException.Forbidden("You can only post documents for your assigned branch.");
        if (!await _branches.ExistsAsync(branchId, cancellationToken))
            throw DomainException.Validation("Branch does not exist or is inactive.");

        var requestHash = BuildRequestHash(input, branchId);
        if (idempotencyKey is not null)
        {
            var check = await _idempotency.BeginAsync(orgId, PurchaseScope, idempotencyKey, requestHash, cancellationToken);
            if (check.Outcome == IdempotencyOutcome.Conflict)
                throw new DomainException(ErrorCodes.IdempotencyConflict, "Idempotency key was already used with a different request payload.", 409);
            if (check.Outcome == IdempotencyOutcome.Replay)
            {
                if (!Guid.TryParse(check.ResponseRef, out var existingId))
                    throw new DomainException(ErrorCodes.InvalidState, "Idempotency record is corrupt.", 500);
                var existing = await _db.Set<PurchaseBill>().AsNoTracking().SingleOrDefaultAsync(b => b.Id == existingId, cancellationToken)
                               ?? throw new DomainException(ErrorCodes.InvalidState, "Idempotency record references a missing purchase bill.", 500);
                return new PostedPurchaseBillResult(existing.Id, existing.DocumentNumber, existing.Series, existing.FiscalYear,
                    existing.TaxableAmount, existing.VatAmount, existing.TotalAmount, existing.PostedAtUtc, AlreadyExisted: true);
            }
        }

        Supplier? supplier = null;
        if (input.SupplierId.HasValue)
        {
            supplier = await _db.Set<Supplier>().SingleOrDefaultAsync(s => s.Id == input.SupplierId.Value && s.IsActive, cancellationToken)
                       ?? throw DomainException.Validation("Supplier does not exist or is inactive.");
        }

        var now = CanonicalTime.TruncateToMicroseconds(_clock.UtcNow);
        var occurredAt = CanonicalTime.TruncateToMicroseconds(input.OccurredAtUtc ?? now);
        if (occurredAt > now.AddMinutes(5)) throw DomainException.Validation("Occurred-at timestamp cannot be in the future.");
        var productIds = input.Lines.Select(l => l.ProductId).Distinct().ToList();
        var products = await _catalog.GetProductsAsync(productIds, cancellationToken);
        var computed = new List<ComputedPurchaseLine>(input.Lines.Count);
        for (var i = 0; i < input.Lines.Count; i++)
        {
            var line = input.Lines[i];
            if (!products.TryGetValue(line.ProductId, out var product))
                throw new DomainException(ErrorCodes.ProductUnavailable, $"Product {line.ProductId} is not available in this store.", 422,
                    new Dictionary<string, object?> { ["lineNumber"] = i + 1, ["productId"] = line.ProductId });
            if (product.IsDeleted)
                throw new DomainException(ErrorCodes.ProductUnavailable, $"Product '{product.Name}' has been deleted.", 422,
                    new Dictionary<string, object?> { ["lineNumber"] = i + 1, ["productId"] = product.Id });
            var description = string.IsNullOrWhiteSpace(line.Description) ? product.Name : line.Description.Trim();
            if (description.Length is < 1 or > 200)
                throw DomainException.Validation($"Line {i + 1}: description must be 1-200 characters.");
            if (line.Quantity <= 0m || line.Quantity > MoneyMath.MaxQuantity || line.Quantity != MoneyMath.RoundQuantity(line.Quantity))
                throw DomainException.Validation($"Line {i + 1}: quantity must be greater than zero with at most 4 decimal places.");
            if (line.UnitCost < 0m || line.UnitCost > MoneyMath.MaxMoney || line.UnitCost != MoneyMath.RoundCost(line.UnitCost))
                throw DomainException.Validation($"Line {i + 1}: unit cost must be a non-negative amount with at most 4 decimal places.");
            if (line.DiscountAmount < 0m || line.DiscountAmount > MoneyMath.MaxMoney || line.DiscountAmount != MoneyMath.RoundMoney(line.DiscountAmount))
                throw DomainException.Validation($"Line {i + 1}: discount must be a non-negative amount with at most 2 decimal places.");
            if (line.VatRate < 0m || line.VatRate > 100m || line.VatRate != MoneyMath.RoundRate(line.VatRate))
                throw DomainException.Validation($"Line {i + 1}: VAT rate must be between 0 and 100 with at most 2 decimal places.");
            // Purchase unit costs are treated as VAT-exclusive; VAT is added per line.
            var calc = _tax.CalculateLine(new TaxCalculationInput(line.Quantity, line.UnitCost, line.DiscountAmount, line.VatRate, PriceIncludesVat: false));
            computed.Add(new ComputedPurchaseLine(i + 1, product, description, line.Quantity, line.UnitCost, line.DiscountAmount, line.VatRate, calc));
        }

        var taxableTotal = MoneyMath.RoundMoney(computed.Sum(l => l.Tax.TaxableAmount));
        var vatTotal = MoneyMath.RoundMoney(computed.Sum(l => l.Tax.VatAmount));
        var grandTotal = MoneyMath.RoundMoney(computed.Sum(l => l.Tax.LineTotal));

        var payments = new List<PurchaseBillPayment>();
        decimal paidTotal = 0m;
        for (var i = 0; i < paymentsInput.Count; i++)
        {
            var p = paymentsInput[i];
            var method = (p.Method ?? string.Empty).Trim();
            if (method.Length is < 1 or > 30) throw DomainException.Validation($"Payment {i + 1}: method must be 1-30 characters.");
            if (p.Amount <= 0m || p.Amount > MoneyMath.MaxMoney || p.Amount != MoneyMath.RoundMoney(p.Amount))
                throw DomainException.Validation($"Payment {i + 1}: amount must be a positive value with at most 2 decimal places.");
            if (p.Reference is { Length: > 100 }) throw DomainException.Validation($"Payment {i + 1}: reference must be at most 100 characters.");
            var enabled = snapshot.Preferences.EnabledPaymentMethods.Any(m => string.Equals(m, method, StringComparison.OrdinalIgnoreCase));
            if (!enabled) throw DomainException.Validation($"Payment method '{method}' is not enabled in store settings.");
            paidTotal += p.Amount;
            payments.Add(new PurchaseBillPayment
            {
                OrgId = orgId,
                BranchId = branchId,
                BillId = Guid.Empty,
                Sequence = i + 1,
                Method = method,
                Amount = p.Amount,
                Reference = string.IsNullOrWhiteSpace(p.Reference) ? null : p.Reference.Trim(),
                CreatedAt = now
            });
        }
        paidTotal = MoneyMath.RoundMoney(paidTotal);
        if (paidTotal > grandTotal)
            throw DomainException.Validation("Payments cannot exceed the purchase bill total.");

        var warehouseId = input.WarehouseId ?? await _stock.GetDefaultWarehouseIdAsync(branchId, cancellationToken)
            ?? throw new DomainException(ErrorCodes.ValidationFailed, "No warehouse is configured for this branch.", 422);

        var series = string.IsNullOrWhiteSpace(input.Series) ? "PB" : input.Series.Trim().ToUpperInvariant();
        if (!Ims.Shared.Documents.DocumentNumberFormatter.IsValidSeries(series))
            throw DomainException.Validation("Series must be 1-10 uppercase letters or digits.");
        var allocated = await _numbers.AllocateNextAsync(series, branchId, occurredAt, cancellationToken);
        var billId = Guid.NewGuid();

        var movements = computed.Where(l => l.Product.TrackStock).Select(l => new StockMovementRequest(
            l.Product.Id, warehouseId, l.Quantity, l.UnitCost, "purchase_bill", billId, allocated.DocumentNumber, occurredAt)).ToList();
        if (movements.Count > 0)
            await _stock.ApplyMovementsAsync(movements, allowNegativeStock: false, cancellationToken);

        var bill = new PurchaseBill
        {
            Id = billId,
            OrgId = orgId,
            BranchId = branchId,
            SupplierId = input.SupplierId,
            SupplierInvoiceNumber = string.IsNullOrWhiteSpace(input.SupplierInvoiceNumber) ? null : input.SupplierInvoiceNumber.Trim(),
            Series = allocated.Series,
            FiscalYear = allocated.FiscalYear,
            DocumentNumber = allocated.DocumentNumber,
            Sequence = allocated.Sequence,
            WarehouseId = warehouseId,
            OccurredAtUtc = occurredAt,
            PostedAtUtc = now,
            BsDate = _calendar.FromUtc(occurredAt).ToString(),
            Status = "posted",
            TaxableAmount = taxableTotal,
            VatAmount = vatTotal,
            TotalAmount = grandTotal,
            PaidAmount = paidTotal,
            Notes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim(),
            CreatedByUserId = _currentUser.UserId,
            CreatedAt = now,
            UpdatedAt = now
        };
        var lines = computed.Select(l => new PurchaseBillLine
        {
            OrgId = orgId,
            BranchId = branchId,
            BillId = bill.Id,
            LineNumber = l.LineNumber,
            ProductId = l.Product.Id,
            Description = l.Description,
            Quantity = l.Quantity,
            UnitCost = l.UnitCost,
            DiscountAmount = l.DiscountAmount,
            VatRate = l.VatRate,
            TaxableAmount = l.Tax.TaxableAmount,
            VatAmount = l.Tax.VatAmount,
            LineTotal = l.Tax.LineTotal
        }).ToList();
        foreach (var p in payments)
        {
            p.BillId = bill.Id;
            p.OrgId = orgId;
            p.BranchId = branchId;
        }
        _db.Set<PurchaseBill>().Add(bill);
        _db.Set<PurchaseBillLine>().AddRange(lines);
        _db.Set<PurchaseBillPayment>().AddRange(payments);

        bill.RaiseDomainEvent(new PurchaseBillPostedEvent(
            orgId, branchId, bill.Id, bill.DocumentNumber, bill.PostedAtUtc,
            bill.TaxableAmount, bill.VatAmount, bill.TotalAmount, bill.PaidAmount,
            payments.OrderBy(p => p.Sequence).Select(p => new InvoicePostedPaymentLine(p.Method, p.Amount)).ToList(),
            occurredAt));

        if (idempotencyKey is not null)
            await _idempotency.RecordAsync(orgId, PurchaseScope, idempotencyKey, requestHash, bill.Id.ToString("D"), cancellationToken);

        await _db.SaveChangesAsync(cancellationToken);
        return new PostedPurchaseBillResult(bill.Id, bill.DocumentNumber, bill.Series, bill.FiscalYear,
            bill.TaxableAmount, bill.VatAmount, bill.TotalAmount, bill.PostedAtUtc);
    }

    public async Task<PagedPurchaseBillsDto> ListBillsAsync(PageRequest page, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, string? search, CancellationToken cancellationToken = default)
    {
        Require(Permissions.PurchaseRead);
        var query = _db.Set<PurchaseBill>().AsNoTracking().AsQueryable();
        if (_currentUser.BranchId.HasValue && !_currentUser.HasPermission(Permissions.AdminManage))
            query = query.Where(b => b.BranchId == _currentUser.BranchId.Value);
        if (fromUtc.HasValue) query = query.Where(b => b.OccurredAtUtc >= fromUtc.Value);
        if (toUtc.HasValue) query = query.Where(b => b.OccurredAtUtc <= toUtc.Value);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(b => b.DocumentNumber.ToLower().Contains(term)
                                     || (b.SupplierInvoiceNumber != null && b.SupplierInvoiceNumber.ToLower().Contains(term)));
        }
        var total = await query.CountAsync(cancellationToken);
        var rows = await query.OrderByDescending(b => b.OccurredAtUtc).ThenByDescending(b => b.PostedAtUtc)
            .Skip(page.Skip).Take(page.NormalizedPageSize).ToListAsync(cancellationToken);
        return new PagedPurchaseBillsDto(
            rows.Select(b => new PurchaseBillSummaryDto(b.Id, b.DocumentNumber, b.Series, b.FiscalYear, b.BranchId, b.SupplierId,
                b.SupplierInvoiceNumber, b.OccurredAtUtc, b.PostedAtUtc, b.BsDate, b.TaxableAmount, b.VatAmount, b.TotalAmount, b.PaidAmount)).ToList(),
            page.NormalizedPage, page.NormalizedPageSize, total, (int)Math.Ceiling(total / (double)page.NormalizedPageSize));
    }

    public async Task<PurchaseBillDetailDto> GetBillAsync(Guid id, CancellationToken cancellationToken = default)
    {
        Require(Permissions.PurchaseRead);
        var bill = await _db.Set<PurchaseBill>().AsNoTracking().SingleOrDefaultAsync(b => b.Id == id, cancellationToken)
                   ?? throw DomainException.NotFound("Purchase bill", id);
        var lines = await _db.Set<PurchaseBillLine>().AsNoTracking().Where(l => l.BillId == id).OrderBy(l => l.LineNumber).ToListAsync(cancellationToken);
        var payments = await _db.Set<PurchaseBillPayment>().AsNoTracking().Where(p => p.BillId == id).OrderBy(p => p.Sequence).ToListAsync(cancellationToken);
        return new PurchaseBillDetailDto(bill.Id, bill.DocumentNumber, bill.Series, bill.FiscalYear, bill.BranchId, bill.WarehouseId,
            bill.SupplierId, bill.SupplierInvoiceNumber, bill.OccurredAtUtc, bill.PostedAtUtc, bill.BsDate, bill.Status,
            bill.TaxableAmount, bill.VatAmount, bill.TotalAmount, bill.PaidAmount, bill.Notes,
            lines.Select(l => new PurchaseBillLineDto(l.Id, l.LineNumber, l.ProductId, l.Description, l.Quantity, l.UnitCost, l.DiscountAmount, l.VatRate, l.TaxableAmount, l.VatAmount, l.LineTotal)).ToList(),
            payments.Select(p => new PurchaseBillPaymentDto(p.Sequence, p.Method, p.Amount, p.Reference)).ToList());
    }

    public async Task<IReadOnlyList<SupplierDto>> ListSuppliersAsync(CancellationToken cancellationToken = default)
    {
        Require(Permissions.PurchaseRead);
        return await _db.Set<Supplier>().AsNoTracking().OrderBy(s => s.Name)
            .Select(s => new SupplierDto(s.Id, s.Name, s.Phone, s.Email, s.Address, s.Pan, s.IsActive)).ToListAsync(cancellationToken);
    }

    public async Task<SupplierDto> CreateSupplierAsync(UpsertSupplierRequest request, CancellationToken cancellationToken = default)
    {
        Require(Permissions.PurchaseManage);
        var v = ValidateSupplier(request);
        var now = _clock.UtcNow;
        var supplier = new Supplier
        {
            OrgId = _currentUser.OrgId!.Value, Name = v.Name, Phone = v.Phone, Email = v.Email, Address = v.Address, Pan = v.Pan,
            IsActive = request.IsActive, CreatedAt = now, UpdatedAt = now
        };
        _db.Set<Supplier>().Add(supplier);
        await _db.SaveChangesAsync(cancellationToken);
        return new SupplierDto(supplier.Id, supplier.Name, supplier.Phone, supplier.Email, supplier.Address, supplier.Pan, supplier.IsActive);
    }

    public async Task<SupplierDto> UpdateSupplierAsync(Guid id, UpsertSupplierRequest request, CancellationToken cancellationToken = default)
    {
        Require(Permissions.PurchaseManage);
        var v = ValidateSupplier(request);
        var supplier = await _db.Set<Supplier>().SingleOrDefaultAsync(s => s.Id == id, cancellationToken)
                       ?? throw DomainException.NotFound("Supplier", id);
        supplier.Name = v.Name;
        supplier.Phone = v.Phone;
        supplier.Email = v.Email;
        supplier.Address = v.Address;
        supplier.Pan = v.Pan;
        supplier.IsActive = request.IsActive;
        supplier.UpdatedAt = _clock.UtcNow;
        await _db.SaveChangesAsync(cancellationToken);
        return new SupplierDto(supplier.Id, supplier.Name, supplier.Phone, supplier.Email, supplier.Address, supplier.Pan, supplier.IsActive);
    }

    private static (string Name, string? Phone, string? Email, string? Address, string? Pan) ValidateSupplier(UpsertSupplierRequest request)
    {
        if (request is null) throw DomainException.Validation("Supplier body is required.");
        var name = (request.Name ?? string.Empty).Trim();
        if (name.Length is < 1 or > 200) throw DomainException.Validation("Supplier name must be 1-200 characters.");
        var phone = string.IsNullOrWhiteSpace(request.Phone) ? null : request.Phone.Trim();
        if (phone is { Length: > 40 }) throw DomainException.Validation("Phone must be at most 40 characters.");
        var email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim();
        if (email is { Length: > 200 }) throw DomainException.Validation("Email must be at most 200 characters.");
        var address = string.IsNullOrWhiteSpace(request.Address) ? null : request.Address.Trim();
        if (address is { Length: > 500 }) throw DomainException.Validation("Address must be at most 500 characters.");
        var pan = string.IsNullOrWhiteSpace(request.Pan) ? null : request.Pan.Trim();
        if (pan is { Length: > 30 }) throw DomainException.Validation("PAN must be at most 30 characters.");
        return (name, phone, email, address, pan);
    }

    private static string BuildRequestHash(PostPurchaseBillInput input, Guid branchId)
    {
        static CanonicalNode Raw(decimal value) => new CanonicalNumber(value.ToString(CultureInfo.InvariantCulture));
        var lines = (input.Lines ?? Array.Empty<PurchaseBillLineInput>()).Select(l => CanonicalNode.Object(
            ("productId", CanonicalNode.String(l.ProductId.ToString("D"))),
            ("description", CanonicalNode.String(l.Description)),
            ("quantity", Raw(l.Quantity)),
            ("unitCost", Raw(l.UnitCost)),
            ("vatRate", Raw(l.VatRate)),
            ("discountAmount", Raw(l.DiscountAmount)))).ToList();
        var payments = (input.Payments ?? Array.Empty<PaymentInput>()).Select(p => CanonicalNode.Object(
            ("method", CanonicalNode.String(p.Method)),
            ("amount", Raw(p.Amount)),
            ("reference", CanonicalNode.String(p.Reference)))).ToList();
        var node = CanonicalNode.Object(
            ("branchId", CanonicalNode.String(branchId.ToString("D"))),
            ("series", CanonicalNode.String(input.Series)),
            ("supplierId", input.SupplierId.HasValue ? CanonicalNode.String(input.SupplierId.Value.ToString("D")) : CanonicalNode.Null),
            ("supplierInvoiceNumber", CanonicalNode.String(input.SupplierInvoiceNumber)),
            ("occurredAtUtc", CanonicalNode.String(input.OccurredAtUtc?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))),
            ("warehouseId", input.WarehouseId.HasValue ? CanonicalNode.String(input.WarehouseId.Value.ToString("D")) : CanonicalNode.Null),
            ("lines", CanonicalNode.Array(lines)),
            ("payments", CanonicalNode.Array(payments)),
            ("notes", CanonicalNode.String(input.Notes)));
        return CanonicalJson.Sha256Hex(node.ToUtf8Bytes());
    }

    private void Require(string permission)
    {
        if (!_currentUser.IsAuthenticated) throw new DomainException(ErrorCodes.Unauthenticated, "Authentication is required.", 401);
        if (!_currentUser.HasPermission(permission)) throw DomainException.Forbidden();
    }

    private sealed record ComputedPurchaseLine(
        int LineNumber,
        ProductSnapshot Product,
        string Description,
        decimal Quantity,
        decimal UnitCost,
        decimal DiscountAmount,
        decimal VatRate,
        TaxCalculationResult Tax);
}
