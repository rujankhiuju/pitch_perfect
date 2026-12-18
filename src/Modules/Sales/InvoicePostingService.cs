using System.Globalization;
using System.Text.Json;
using Ims.Shared.Contracts;
using Ims.Shared.Documents;
using Ims.Shared.Errors;
using Ims.Shared.Idempotency;
using Ims.Shared.Money;
using Ims.Shared.Outbox;
using Ims.Shared.Security;
using Ims.Shared.Serialization;
using Ims.Shared.Time;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Ims.Modules.Sales;

public sealed class InvoicePostingService : IInvoicePostingService
{
    private const string InvoiceScope = "sales.invoice.post";
    private const string CreditNoteScope = "sales.credit_note.post";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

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
    private readonly IOutboxWriter _outbox;
    private readonly IBranchDirectory _branches;

    public InvoicePostingService(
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
        IOutboxWriter outbox,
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
        _outbox = outbox;
        _branches = branches;
    }

    public async Task<PostedInvoiceResult> PostAsync(PostInvoiceInput input, CancellationToken cancellationToken = default)
    {
        RequireAuthenticated();
        if (!_currentUser.HasPermission(Permissions.SalesSell) && !_currentUser.HasPermission(Permissions.SyncManage))
            throw DomainException.Forbidden();
        if (input is null) throw DomainException.Validation("Invoice body is required.");
        EnsureActiveTransaction();

        var orgId = _currentUser.OrgId!.Value;
        var snapshot = await _settings.GetSnapshotAsync(cancellationToken);
        _settings.EnsureInvoiceIdentity(snapshot);

        var source = string.Equals(input.Source, "offline", StringComparison.OrdinalIgnoreCase) ? "offline" : "online";
        var branchId = await ResolveBranchAsync(input.BranchId, snapshot, cancellationToken);
        var now = CanonicalTime.TruncateToMicroseconds(_clock.UtcNow);
        var occurredAt = CanonicalTime.TruncateToMicroseconds(input.OccurredAtUtc ?? now);
        if (occurredAt > now.AddMinutes(5)) throw DomainException.Validation("Occurred-at timestamp cannot be in the future.");
        if (input.Notes is { Length: > 500 }) throw DomainException.Validation("Invoice notes must be at most 500 characters.");
        if (input.Lines is null || input.Lines.Count == 0) throw DomainException.Validation("At least one invoice line is required.");
        if (input.Lines.Count > 500) throw DomainException.Validation("At most 500 invoice lines are allowed.");
        if (input.Payments is null) input = input with { Payments = Array.Empty<PaymentInput>() };
        if (input.Payments.Count > 20) throw DomainException.Validation("At most 20 payment lines are allowed.");
        var idempotencyKey = string.IsNullOrWhiteSpace(input.IdempotencyKey) ? null : input.IdempotencyKey.Trim();
        if (idempotencyKey is { Length: > 100 }) throw DomainException.Validation("Idempotency key must be at most 100 characters.");

        var requestHash = BuildInvoiceRequestHash(input, branchId, source);
        if (idempotencyKey is not null)
        {
            var check = await _idempotency.BeginAsync(orgId, InvoiceScope, idempotencyKey, requestHash, cancellationToken);
            if (check.Outcome == IdempotencyOutcome.Conflict)
                throw new DomainException(ErrorCodes.IdempotencyConflict, "Idempotency key was already used with a different request payload.", 409);
            if (check.Outcome == IdempotencyOutcome.Replay)
            {
                if (!Guid.TryParse(check.ResponseRef, out var existingId))
                    throw new DomainException(ErrorCodes.InvalidState, "Idempotency record is corrupt.", 500);
                return await BuildReplayResultAsync(existingId, cancellationToken);
            }
        }

        var bsDate = _calendar.FromUtc(occurredAt).ToString();
        var computedFiscalYear = _calendar.GetFiscalYear(occurredAt).ToString();
        var productIds = input.Lines.Where(l => l.ProductId.HasValue).Select(l => l.ProductId!.Value).Distinct().ToList();
        var products = await _catalog.GetProductsAsync(productIds, cancellationToken);
        var inclusive = source == "offline" ? input.PreferInclusivePricing : snapshot.Preferences.PricesVatInclusive;
        var elapsedReview = new SortedSet<string>(StringComparer.Ordinal);
        if (source == "offline" && input.PreferInclusivePricing != snapshot.Preferences.PricesVatInclusive)
            elapsedReview.Add("pricing_mode_changed");

        var computedLines = new List<ComputedLine>(input.Lines.Count);
        for (var i = 0; i < input.Lines.Count; i++)
        {
            var line = input.Lines[i];
            ProductSnapshot? product = null;
            string description;
            string? sku;
            string? unitName;
            decimal unitPrice;
            decimal vatRate;

            if (line.ProductId.HasValue)
            {
                if (!products.TryGetValue(line.ProductId.Value, out product))
                    throw new DomainException(ErrorCodes.ProductUnavailable, $"Product {line.ProductId} is not available in this store.", 422,
                        new Dictionary<string, object?> { ["lineNumber"] = i + 1, ["productId"] = line.ProductId });
                if (source == "online")
                {
                    if (product.IsDeleted || !product.IsActive)
                        throw new DomainException(ErrorCodes.ProductUnavailable, $"Product '{product.Name}' is not active.", 422,
                            new Dictionary<string, object?> { ["lineNumber"] = i + 1, ["productId"] = product.Id });
                    description = product.Name;
                    sku = product.Sku;
                    unitName = product.UnitName;
                    vatRate = product.VatRate;
                    // Authoritative catalog price unless an authorized manager override was supplied.
                    if (line.UnitPrice != product.SalePrice)
                    {
                        if (!input.PriceOverrideAuthorized)
                            throw new DomainException(ErrorCodes.ReauthRequired, "Price override requires manager re-authorization.", 403,
                                new Dictionary<string, object?> { ["lineNumber"] = i + 1, ["productId"] = product.Id, ["catalogPrice"] = product.SalePrice, ["requestedPrice"] = line.UnitPrice });
                        elapsedReview.Add("price_override");
                        unitPrice = line.UnitPrice;
                    }
                    else
                    {
                        unitPrice = product.SalePrice;
                    }
                }
                else
                {
                    description = string.IsNullOrWhiteSpace(line.Description) ? product.Name : line.Description.Trim();
                    sku = string.IsNullOrWhiteSpace(line.Sku) ? product.Sku : line.Sku.Trim();
                    unitName = string.IsNullOrWhiteSpace(line.UnitName) ? product.UnitName : line.UnitName.Trim();
                    unitPrice = line.UnitPrice;
                    vatRate = line.VatRate;
                    if (product.IsDeleted || !product.IsActive) elapsedReview.Add("inactive_product");
                    if (line.UnitPrice != product.SalePrice || line.VatRate != product.VatRate) elapsedReview.Add("price_override");
                }
            }
            else
            {
                description = (line.Description ?? string.Empty).Trim();
                sku = string.IsNullOrWhiteSpace(line.Sku) ? null : line.Sku.Trim();
                unitName = string.IsNullOrWhiteSpace(line.UnitName) ? null : line.UnitName.Trim();
                unitPrice = line.UnitPrice;
                vatRate = line.VatRate;
                if (source == "online" && !_currentUser.HasPermission(Permissions.SalesPriceOverride))
                    throw new DomainException(ErrorCodes.ReauthRequired, "Custom-priced lines require manager permission.", 403);
            }

            if (description.Length is < 1 or > 200)
                throw DomainException.Validation($"Line {i + 1}: description must be 1-200 characters.");
            if (line.Quantity <= 0m || line.Quantity > MoneyMath.MaxQuantity || line.Quantity != MoneyMath.RoundQuantity(line.Quantity))
                throw DomainException.Validation($"Line {i + 1}: quantity must be greater than zero with at most 4 decimal places.");
            if (unitPrice < 0m || unitPrice > MoneyMath.MaxMoney || unitPrice != MoneyMath.RoundMoney(unitPrice))
                throw DomainException.Validation($"Line {i + 1}: unit price must be a non-negative amount with at most 2 decimal places.");
            if (line.DiscountAmount < 0m || line.DiscountAmount > MoneyMath.MaxMoney || line.DiscountAmount != MoneyMath.RoundMoney(line.DiscountAmount))
                throw DomainException.Validation($"Line {i + 1}: discount must be a non-negative amount with at most 2 decimal places.");
            if (vatRate < 0m || vatRate > 100m || vatRate != MoneyMath.RoundRate(vatRate))
                throw DomainException.Validation($"Line {i + 1}: VAT rate must be between 0 and 100 with at most 2 decimal places.");

            var calc = _tax.CalculateLine(new TaxCalculationInput(line.Quantity, unitPrice, line.DiscountAmount, vatRate, inclusive));
            computedLines.Add(new ComputedLine(i + 1, line.ProductId, product, sku, description, unitName, line.Quantity, unitPrice, line.DiscountAmount, vatRate, calc));
        }

        var taxableTotal = MoneyMath.RoundMoney(computedLines.Sum(l => l.Tax.TaxableAmount));
        var vatTotal = MoneyMath.RoundMoney(computedLines.Sum(l => l.Tax.VatAmount));
        var grandTotal = MoneyMath.RoundMoney(computedLines.Sum(l => l.Tax.LineTotal));

        // Payments validation.
        var payments = new List<Payment>();
        decimal paidTotal = 0m;
        for (var i = 0; i < input.Payments.Count; i++)
        {
            var p = input.Payments[i];
            var method = (p.Method ?? string.Empty).Trim();
            if (method.Length is < 1 or > 30) throw DomainException.Validation($"Payment {i + 1}: method must be 1-30 characters.");
            if (p.Amount <= 0m || p.Amount > MoneyMath.MaxMoney || p.Amount != MoneyMath.RoundMoney(p.Amount))
                throw DomainException.Validation($"Payment {i + 1}: amount must be a positive value with at most 2 decimal places.");
            if (p.Reference is { Length: > 100 }) throw DomainException.Validation($"Payment {i + 1}: reference must be at most 100 characters.");
            var enabled = snapshot.Preferences.EnabledPaymentMethods.Any(m => string.Equals(m, method, StringComparison.OrdinalIgnoreCase));
            if (source == "online" && !enabled)
                throw DomainException.Validation($"Payment method '{method}' is not enabled in store settings.");
            if (source == "offline" && !enabled) elapsedReview.Add("payment_method_not_enabled");
            paidTotal += p.Amount;
            payments.Add(new Payment
            {
                OrgId = orgId,
                BranchId = branchId,
                InvoiceId = Guid.Empty,
                Sequence = i + 1,
                Method = method,
                Amount = p.Amount,
                Reference = string.IsNullOrWhiteSpace(p.Reference) ? null : p.Reference.Trim(),
                CreatedAt = now
            });
        }
        paidTotal = MoneyMath.RoundMoney(paidTotal);
        if (grandTotal > 0m && payments.Count == 0 && source == "online")
            throw DomainException.Validation("At least one payment is required.");

        Customer? customer = null;
        if (input.CustomerId.HasValue)
        {
            customer = await _db.Set<Customer>().SingleOrDefaultAsync(c => c.Id == input.CustomerId.Value && c.IsActive, cancellationToken)
                       ?? throw DomainException.Validation("Customer does not exist or is inactive.");
        }

        var changeDue = paidTotal > grandTotal ? MoneyMath.RoundMoney(paidTotal - grandTotal) : 0m;
        var unpaid = MoneyMath.RoundMoney(grandTotal - Math.Min(grandTotal, paidTotal));
        if (unpaid > 0m)
        {
            elapsedReview.Add("credit_sale");
            if (customer is null)
            {
                if (source == "online")
                    throw DomainException.Validation("Payments do not cover the invoice total. Select a customer for a credit sale.");
                elapsedReview.Add("credit_sale_without_customer");
            }
            else
            {
                var outstanding = await _db.Set<Invoice>().AsNoTracking()
                    .Where(inv => inv.CustomerId == customer.Id && inv.Status == InvoiceStatuses.Posted)
                    .SumAsync(inv => (decimal?)(inv.TotalAmount - (inv.PaidAmount - inv.ChangeDue)), cancellationToken) ?? 0m;
                outstanding = MoneyMath.RoundMoney(Math.Max(0m, outstanding));
                if (outstanding + unpaid > customer.CreditLimit)
                {
                    if (source == "online")
                        throw new DomainException(ErrorCodes.CreditLimitExceeded,
                            $"Credit limit exceeded for customer '{customer.Name}': limit {MoneyMath.FormatMoney(customer.CreditLimit)}, outstanding {MoneyMath.FormatMoney(outstanding)}, new credit {MoneyMath.FormatMoney(unpaid)}.",
                            409,
                            new Dictionary<string, object?> { ["creditLimit"] = customer.CreditLimit, ["outstanding"] = outstanding, ["requestedCredit"] = unpaid });
                    elapsedReview.Add("credit_limit_exceeded");
                }
            }
        }

        // Invoice number: online allocates gap-free inside this transaction; offline uses the reserved block number.
        var invoiceId = Guid.NewGuid();
        string series;
        string fiscalYear;
        long sequence;
        string documentNumber;
        if (!string.IsNullOrWhiteSpace(input.DocumentNumber))
        {
            if (source != "offline")
                throw new DomainException(ErrorCodes.InvalidDocumentNumber, "A document number may only be supplied for offline sales.", 422);
            if (!DocumentNumberFormatter.TryParse(input.DocumentNumber, out series, out var parsedFy, out sequence))
                throw new DomainException(ErrorCodes.InvalidDocumentNumber, $"Document number '{input.DocumentNumber}' is invalid.", 422);
            if (!string.Equals(parsedFy, computedFiscalYear, StringComparison.Ordinal))
                throw new DomainException(ErrorCodes.InvalidDocumentNumber, $"Document number fiscal year {parsedFy} does not match the sale date fiscal year {computedFiscalYear}.", 422);
            if (!string.IsNullOrWhiteSpace(input.Series) && !string.Equals(input.Series.Trim().ToUpperInvariant(), series, StringComparison.Ordinal))
                throw new DomainException(ErrorCodes.InvalidDocumentNumber, "Document number series does not match the supplied series.", 422);
            fiscalYear = parsedFy;
            documentNumber = input.DocumentNumber.Trim();
            await _numbers.ValidateOfflineNumberAsync(branchId, series, fiscalYear, documentNumber, input.NumberBlockId, cancellationToken);
        }
        else
        {
            if (source == "offline")
                throw new DomainException(ErrorCodes.InvalidDocumentNumber, "Offline sales must carry the reserved document number from the device block.", 422);
            var allocated = await _numbers.AllocateNextAsync(input.Series, branchId, occurredAt, cancellationToken);
            series = allocated.Series;
            fiscalYear = allocated.FiscalYear;
            sequence = allocated.Sequence;
            documentNumber = allocated.DocumentNumber;
        }

        var warehouseId = input.WarehouseId ?? await _stock.GetDefaultWarehouseIdAsync(branchId, cancellationToken)
            ?? throw new DomainException(ErrorCodes.ValidationFailed, "No warehouse is configured for this branch.", 422);

        // Stock: offline sales are always posted even with insufficient stock and flagged for review.
        var stockMovements = new List<StockMovementRequest>();
        foreach (var line in computedLines)
        {
            if (line.ProductId.HasValue && line.Product is { TrackStock: true })
            {
                stockMovements.Add(new StockMovementRequest(
                    line.ProductId.Value,
                    warehouseId,
                    -line.Quantity,
                    line.Product.PurchasePrice,
                    "invoice",
                    invoiceId,
                    documentNumber,
                    occurredAt));
            }
        }
        if (stockMovements.Count > 0)
        {
            var allowNegative = input.AllowOversell || source == "offline" || snapshot.Preferences.AllowNegativeStock;
            var stockResults = await _stock.ApplyMovementsAsync(stockMovements, allowNegative, cancellationToken);
            if (stockResults.Any(r => r.Oversell)) elapsedReview.Add("oversell");
        }

        // Invoice hash chain: lock (org, branch, series, fiscal_year) head and append.
        var head = await LockChainHeadAsync(orgId, branchId, series, fiscalYear, now, cancellationToken);
        var prevHash = string.IsNullOrEmpty(head.LastHash) ? InvoiceCanonicalizer.GenesisPrevHash : head.LastHash;
        var chainSequence = head.LastChainSequence + 1;

        var invoice = new Invoice
        {
            Id = invoiceId,
            OrgId = orgId,
            BranchId = branchId,
            Series = series,
            FiscalYear = fiscalYear,
            DocumentNumber = documentNumber,
            Sequence = sequence,
            ChainSequence = chainSequence,
            Status = InvoiceStatuses.Posted,
            Source = source,
            CustomerId = input.CustomerId,
            WarehouseId = warehouseId,
            CashierUserId = _currentUser.UserId,
            DeviceId = input.DeviceId ?? _currentUser.DeviceId,
            OccurredAtUtc = occurredAt,
            PostedAtUtc = now,
            BsDate = bsDate,
            PricesVatInclusive = inclusive,
            TaxableAmount = taxableTotal,
            VatAmount = vatTotal,
            TotalAmount = grandTotal,
            PaidAmount = paidTotal,
            ChangeDue = changeDue,
            Notes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim(),
            FlaggedForReview = elapsedReview.Count > 0,
            ReviewReasons = elapsedReview.ToArray(),
            PrevHash = prevHash,
            StoreSnapshotJson = JsonSerializer.Serialize(snapshot.Identity, JsonOptions),
            CreatedAt = now,
            UpdatedAt = now
        };

        var lineEntities = new List<InvoiceLine>(computedLines.Count);
        foreach (var l in computedLines)
        {
            lineEntities.Add(new InvoiceLine
            {
                OrgId = orgId,
                BranchId = branchId,
                InvoiceId = invoice.Id,
                LineNumber = l.LineNumber,
                ProductId = l.ProductId,
                Sku = l.Sku,
                Description = l.Description,
                UnitName = l.UnitName,
                Quantity = l.Quantity,
                UnitPrice = l.UnitPrice,
                DiscountAmount = l.DiscountAmount,
                VatRate = l.VatRate,
                GrossAmount = l.Tax.Gross,
                TaxableAmount = l.Tax.TaxableAmount,
                VatAmount = l.Tax.VatAmount,
                LineTotal = l.Tax.LineTotal
            });
        }
        foreach (var p in payments)
        {
            p.InvoiceId = invoice.Id;
            p.OrgId = orgId;
            p.BranchId = branchId;
        }

        invoice.InvoiceHash = InvoiceCanonicalizer.BuildInvoiceHash(invoice, lineEntities, payments);
        head.LastHash = invoice.InvoiceHash;
        head.LastChainSequence = chainSequence;
        head.LastInvoiceId = invoice.Id;
        head.UpdatedAt = now;

        _db.Set<Invoice>().Add(invoice);
        _db.Set<InvoiceLine>().AddRange(lineEntities);
        _db.Set<Payment>().AddRange(payments);

        await _outbox.EnqueueAsync(
            "cbms.invoice.submit",
            orgId,
            branchId,
            invoice.Id,
            JsonSerializer.Serialize(new
            {
                invoiceId = invoice.Id,
                documentNumber = invoice.DocumentNumber,
                series = invoice.Series,
                fiscalYear = invoice.FiscalYear,
                occurredAtUtc = invoice.OccurredAtUtc,
                postedAtUtc = invoice.PostedAtUtc,
                taxableAmount = invoice.TaxableAmount,
                vatAmount = invoice.VatAmount,
                totalAmount = invoice.TotalAmount,
                source = invoice.Source
            }, JsonOptions),
            cancellationToken);

        invoice.RaiseDomainEvent(new InvoicePostedEvent(
            orgId, branchId, invoice.Id, invoice.DocumentNumber, invoice.PostedAtUtc,
            invoice.TaxableAmount, invoice.VatAmount, invoice.TotalAmount, invoice.PaidAmount,
            payments.OrderBy(p => p.Sequence).Select(p => new InvoicePostedPaymentLine(p.Method, p.Amount)).ToList(),
            invoice.PostedAtUtc));

        if (idempotencyKey is not null)
            await _idempotency.RecordAsync(orgId, InvoiceScope, idempotencyKey, requestHash, invoice.Id.ToString("D"), cancellationToken);

        await _db.SaveChangesAsync(cancellationToken);

        return new PostedInvoiceResult(
            invoice.Id, invoice.DocumentNumber, invoice.Series, invoice.FiscalYear, invoice.PostedAtUtc,
            invoice.TaxableAmount, invoice.VatAmount, invoice.TotalAmount, invoice.PaidAmount,
            invoice.InvoiceHash, invoice.PrevHash, invoice.FlaggedForReview, invoice.ReviewReasons.ToList());
    }

    public async Task<PostedCreditNoteResult> PostCreditNoteAsync(PostCreditNoteInput input, CancellationToken cancellationToken = default)
    {
        RequireAuthenticated();
        if (!_currentUser.HasPermission(Permissions.SalesVoid)) throw DomainException.Forbidden();
        if (input is null) throw DomainException.Validation("Credit note body is required.");
        EnsureActiveTransaction();
        var orgId = _currentUser.OrgId!.Value;
        var snapshot = await _settings.GetSnapshotAsync(cancellationToken);
        _settings.EnsureInvoiceIdentity(snapshot);
        var reason = (input.Reason ?? string.Empty).Trim();
        if (reason.Length is < 1 or > 300) throw DomainException.Validation("Credit note reason must be 1-300 characters.");
        if (input.Lines is null || input.Lines.Count == 0) throw DomainException.Validation("At least one credit note line is required.");
        if (input.Lines.Count > 500) throw DomainException.Validation("At most 500 credit note lines are allowed.");
        var idempotencyKey = string.IsNullOrWhiteSpace(input.IdempotencyKey) ? null : input.IdempotencyKey.Trim();
        if (idempotencyKey is { Length: > 100 }) throw DomainException.Validation("Idempotency key must be at most 100 characters.");

        var requestHash = BuildCreditNoteRequestHash(input);
        if (idempotencyKey is not null)
        {
            var check = await _idempotency.BeginAsync(orgId, CreditNoteScope, idempotencyKey, requestHash, cancellationToken);
            if (check.Outcome == IdempotencyOutcome.Conflict)
                throw new DomainException(ErrorCodes.IdempotencyConflict, "Idempotency key was already used with a different request payload.", 409);
            if (check.Outcome == IdempotencyOutcome.Replay)
            {
                if (!Guid.TryParse(check.ResponseRef, out var existingId)) throw new DomainException(ErrorCodes.InvalidState, "Idempotency record is corrupt.", 500);
                var existing = await _db.Set<CreditNote>().AsNoTracking().SingleAsync(c => c.Id == existingId, cancellationToken);
                return new PostedCreditNoteResult(existing.Id, existing.DocumentNumber, existing.InvoiceId, existing.TaxableAmount, existing.VatAmount, existing.TotalAmount, existing.FlaggedForReview);
            }
        }

        var invoice = await _db.Set<Invoice>().AsNoTracking().SingleOrDefaultAsync(i => i.Id == input.InvoiceId, cancellationToken)
                      ?? throw DomainException.NotFound("Invoice", input.InvoiceId);
        if (invoice.Status != InvoiceStatuses.Posted) throw new DomainException(ErrorCodes.InvalidState, "Only posted invoices can be credited.", 409);
        if (_currentUser.BranchId.HasValue && _currentUser.BranchId != invoice.BranchId && !_currentUser.HasPermission(Permissions.AdminManage))
            throw DomainException.Forbidden("This invoice belongs to another branch.");
        var originalLines = await _db.Set<InvoiceLine>().AsNoTracking().Where(l => l.InvoiceId == invoice.Id).OrderBy(l => l.LineNumber).ToListAsync(cancellationToken);
        var originalById = originalLines.ToDictionary(l => l.Id);
        var originals = input.Lines.Select(l => l.OriginalInvoiceLineId).ToList();
        if (originals.Any(id => id is null) || originals.Distinct().Count() != originals.Count)
            throw DomainException.Validation("Each credit line must reference a unique original invoice line.");
        var originalIds = originals.Select(id => id!.Value).ToList();
        var priorCredits = await _db.Set<CreditNoteLine>().AsNoTracking()
            .Where(l => originalIds.Contains(l.OriginalInvoiceLineId))
            .GroupBy(l => l.OriginalInvoiceLineId)
            .Select(g => new
            {
                OriginalLineId = g.Key,
                Quantity = g.Sum(x => x.Quantity),
                Discount = g.Sum(x => x.DiscountAmount),
                Taxable = g.Sum(x => x.TaxableAmount),
                Vat = g.Sum(x => x.VatAmount),
                Total = g.Sum(x => x.LineTotal)
            })
            .ToListAsync(cancellationToken);
        var credited = priorCredits.ToDictionary(c => c.OriginalLineId);

        var now = CanonicalTime.TruncateToMicroseconds(_clock.UtcNow);
        var occurredAt = CanonicalTime.TruncateToMicroseconds(input.OccurredAtUtc ?? now);
        if (occurredAt > now.AddMinutes(5)) throw DomainException.Validation("Occurred-at timestamp cannot be in the future.");
        var bsDate = _calendar.FromUtc(occurredAt).ToString();
        var review = new SortedSet<string>(StringComparer.Ordinal);
        var computed = new List<ComputedCreditLine>();
        foreach (var line in input.Lines)
        {
            var originalId = line.OriginalInvoiceLineId!.Value;
            if (!originalById.TryGetValue(originalId, out var original))
                throw DomainException.Validation($"Original invoice line {originalId} does not belong to invoice {invoice.DocumentNumber}.");
            if (line.Quantity <= 0m || line.Quantity != MoneyMath.RoundQuantity(line.Quantity))
                throw DomainException.Validation("Credit quantity must be greater than zero with at most 4 decimal places.");
            credited.TryGetValue(originalId, out var prior);
            var alreadyQty = prior?.Quantity ?? 0m;
            var remainingQty = MoneyMath.RoundQuantity(original.Quantity - alreadyQty);
            if (line.Quantity > remainingQty)
                throw DomainException.Validation($"Credit quantity {MoneyMath.FormatQuantity(line.Quantity)} exceeds remaining creditable quantity {MoneyMath.FormatQuantity(remainingQty)} for '{original.Description}'.");
            var isFullRemaining = line.Quantity == remainingQty;
            var alreadyDiscount = prior?.Discount ?? 0m;
            var remainingDiscount = MoneyMath.RoundMoney(original.DiscountAmount - alreadyDiscount);
            decimal discount;
            if (isFullRemaining) discount = remainingDiscount;
            else
            {
                discount = MoneyMath.RoundMoney(original.DiscountAmount * line.Quantity / original.Quantity);
                if (discount > remainingDiscount) discount = Math.Max(0m, remainingDiscount);
            }
            var calc = _tax.CalculateLine(new TaxCalculationInput(line.Quantity, original.UnitPrice, discount, original.VatRate, invoice.PricesVatInclusive));
            var remainingTaxable = MoneyMath.RoundMoney(original.TaxableAmount - (prior?.Taxable ?? 0m));
            var remainingVat = MoneyMath.RoundMoney(original.VatAmount - (prior?.Vat ?? 0m));
            var remainingTotal = MoneyMath.RoundMoney(original.LineTotal - (prior?.Total ?? 0m));
            decimal taxable, vat, total;
            if (isFullRemaining)
            {
                taxable = remainingTaxable;
                vat = remainingVat;
                total = remainingTotal;
            }
            else
            {
                taxable = calc.TaxableAmount;
                vat = calc.VatAmount;
                total = calc.LineTotal;
                if (taxable > remainingTaxable || vat > remainingVat || total > remainingTotal)
                    throw DomainException.Validation($"Credit for '{original.Description}' exceeds the remaining creditable amount. Credit the full remaining quantity instead.");
            }
            computed.Add(new ComputedCreditLine(original, line.Quantity, discount, taxable, vat, total));
        }

        var taxableTotal = MoneyMath.RoundMoney(computed.Sum(l => l.Taxable));
        var vatTotal = MoneyMath.RoundMoney(computed.Sum(l => l.Vat));
        var grandTotal = MoneyMath.RoundMoney(computed.Sum(l => l.Total));
        var allocated = await _numbers.AllocateNextAsync(DocumentSeriesKinds.CreditNote, invoice.BranchId, occurredAt, cancellationToken);

        var creditNoteId = Guid.NewGuid();
        if (input.Restock)
        {
            var restockProductIds = computed.Where(l => l.Original.ProductId.HasValue).Select(l => l.Original.ProductId!.Value).Distinct().ToList();
            var products = await _catalog.GetProductsAsync(restockProductIds, cancellationToken);
            var movements = new List<StockMovementRequest>();
            foreach (var l in computed)
            {
                if (!l.Original.ProductId.HasValue) continue;
                if (!products.TryGetValue(l.Original.ProductId.Value, out var product))
                {
                    review.Add("restock_skipped_product_missing");
                    continue;
                }
                if (!product.TrackStock) continue;
                movements.Add(new StockMovementRequest(product.Id, invoice.WarehouseId, l.Quantity, product.PurchasePrice, "credit_note", creditNoteId, allocated.DocumentNumber, occurredAt));
            }
            if (movements.Count > 0) await _stock.ApplyMovementsAsync(movements, allowNegativeStock: true, cancellationToken);
        }

        var creditNote = new CreditNote
        {
            Id = creditNoteId,
            OrgId = orgId,
            BranchId = invoice.BranchId,
            InvoiceId = invoice.Id,
            Series = allocated.Series,
            FiscalYear = allocated.FiscalYear,
            DocumentNumber = allocated.DocumentNumber,
            Sequence = allocated.Sequence,
            Status = InvoiceStatuses.Posted,
            Reason = reason,
            Source = "online",
            CustomerId = invoice.CustomerId,
            WarehouseId = invoice.WarehouseId,
            CashierUserId = _currentUser.UserId,
            OccurredAtUtc = occurredAt,
            PostedAtUtc = now,
            BsDate = bsDate,
            PricesVatInclusive = invoice.PricesVatInclusive,
            TaxableAmount = taxableTotal,
            VatAmount = vatTotal,
            TotalAmount = grandTotal,
            Restock = input.Restock,
            FlaggedForReview = review.Count > 0,
            ReviewReasons = review.ToArray(),
            StoreSnapshotJson = JsonSerializer.Serialize(snapshot.Identity, JsonOptions),
            CreatedAt = now
        };
        var noteLines = computed.Select(l => new CreditNoteLine
        {
            OrgId = orgId,
            BranchId = invoice.BranchId,
            CreditNoteId = creditNote.Id,
            OriginalInvoiceLineId = l.Original.Id,
            ProductId = l.Original.ProductId,
            Description = l.Original.Description,
            Quantity = l.Quantity,
            UnitPrice = l.Original.UnitPrice,
            DiscountAmount = l.Discount,
            VatRate = l.Original.VatRate,
            TaxableAmount = l.Taxable,
            VatAmount = l.Vat,
            LineTotal = l.Total
        }).ToList();
        _db.Set<CreditNote>().Add(creditNote);
        _db.Set<CreditNoteLine>().AddRange(noteLines);
        creditNote.RaiseDomainEvent(new CreditNotePostedEvent(orgId, invoice.BranchId, creditNote.Id, invoice.Id, creditNote.DocumentNumber, creditNote.PostedAtUtc, creditNote.TaxableAmount, creditNote.VatAmount, creditNote.TotalAmount, creditNote.OccurredAtUtc));

        await _outbox.EnqueueAsync("cbms.credit_note.submit", orgId, invoice.BranchId, creditNote.Id,
            JsonSerializer.Serialize(new
            {
                creditNoteId = creditNote.Id,
                invoiceId = invoice.Id,
                originalDocumentNumber = invoice.DocumentNumber,
                documentNumber = creditNote.DocumentNumber,
                occurredAtUtc = creditNote.OccurredAtUtc,
                postedAtUtc = creditNote.PostedAtUtc,
                taxableAmount = creditNote.TaxableAmount,
                vatAmount = creditNote.VatAmount,
                totalAmount = creditNote.TotalAmount
            }, JsonOptions), cancellationToken);

        if (idempotencyKey is not null)
            await _idempotency.RecordAsync(orgId, CreditNoteScope, idempotencyKey, requestHash, creditNote.Id.ToString("D"), cancellationToken);

        await _db.SaveChangesAsync(cancellationToken);

        return new PostedCreditNoteResult(creditNote.Id, creditNote.DocumentNumber, invoice.Id, creditNote.TaxableAmount, creditNote.VatAmount, creditNote.TotalAmount, creditNote.FlaggedForReview);
    }

    public async Task<PostedCreditNoteResult> VoidAsync(Guid invoiceId, string? reason, string? idempotencyKey, CancellationToken cancellationToken = default)
    {
        RequireAuthenticated();
        if (!_currentUser.HasPermission(Permissions.SalesVoid)) throw DomainException.Forbidden();
        EnsureActiveTransaction();
        var invoice = await _db.Set<Invoice>().AsNoTracking().SingleOrDefaultAsync(i => i.Id == invoiceId, cancellationToken)
                      ?? throw DomainException.NotFound("Invoice", invoiceId);
        if (invoice.Status != InvoiceStatuses.Posted)
            throw new DomainException(ErrorCodes.InvalidState, "Only posted invoices can be voided.", 409);
        if (_currentUser.BranchId.HasValue && _currentUser.BranchId != invoice.BranchId && !_currentUser.HasPermission(Permissions.AdminManage))
            throw DomainException.Forbidden("This invoice belongs to another branch.");
        var lines = await _db.Set<InvoiceLine>().AsNoTracking()
            .Where(l => l.InvoiceId == invoiceId).OrderBy(l => l.LineNumber).ToListAsync(cancellationToken);
        var lineIds = lines.Select(l => l.Id).ToList();
        var credited = await _db.Set<CreditNoteLine>().AsNoTracking()
            .Where(l => lineIds.Contains(l.OriginalInvoiceLineId))
            .GroupBy(l => l.OriginalInvoiceLineId)
            .Select(g => new { g.Key, Quantity = g.Sum(x => x.Quantity) })
            .ToListAsync(cancellationToken);
        var creditedMap = credited.ToDictionary(x => x.Key, x => x.Quantity);
        var creditLines = new List<CreditNoteLineInput>();
        foreach (var line in lines)
        {
            var prior = creditedMap.TryGetValue(line.Id, out var q) ? q : 0m;
            var remaining = MoneyMath.RoundQuantity(line.Quantity - prior);
            if (remaining <= 0m) continue;
            creditLines.Add(new CreditNoteLineInput(line.Id, line.ProductId, line.Description, remaining, line.UnitPrice, line.DiscountAmount, line.VatRate));
        }
        if (creditLines.Count == 0)
            throw new DomainException(ErrorCodes.InvalidState, "Invoice has no remaining creditable lines to void.", 409);
        var noteReason = string.IsNullOrWhiteSpace(reason) ? "Void invoice" : reason.Trim();
        return await PostCreditNoteAsync(new PostCreditNoteInput(invoiceId, null, creditLines, noteReason, idempotencyKey, Restock: true), cancellationToken);
    }

    private async Task<PostedInvoiceResult> BuildReplayResultAsync(Guid invoiceId, CancellationToken cancellationToken)
    {
        var invoice = await _db.Set<Invoice>().AsNoTracking().SingleOrDefaultAsync(i => i.Id == invoiceId, cancellationToken)
                      ?? throw new DomainException(ErrorCodes.InvalidState, "Idempotency record references a missing invoice.", 500);
        return new PostedInvoiceResult(
            invoice.Id, invoice.DocumentNumber, invoice.Series, invoice.FiscalYear, invoice.PostedAtUtc,
            invoice.TaxableAmount, invoice.VatAmount, invoice.TotalAmount, invoice.PaidAmount,
            invoice.InvoiceHash, invoice.PrevHash, invoice.FlaggedForReview, invoice.ReviewReasons.ToList(), AlreadyExisted: true);
    }

    private async Task<InvoiceChainHead> LockChainHeadAsync(Guid orgId, Guid branchId, string series, string fiscalYear, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var connection = _db.Database.GetDbConnection();
        var transaction = _db.Database.CurrentTransaction!;
        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sales.invoice_chain_heads (org_id, branch_id, series, fiscal_year, last_hash, last_chain_sequence, updated_at)
            VALUES ({orgId}, {branchId}, {series}, {fiscalYear}, {string.Empty}, 0, {now})
            ON CONFLICT (org_id, branch_id, series, fiscal_year) DO NOTHING
            """, cancellationToken);
        // Lock the head row with SELECT ... FOR UPDATE, then load the tracked entity.
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction.GetDbTransaction();
            command.CommandText = """
                SELECT org_id FROM sales.invoice_chain_heads
                WHERE org_id = @org AND branch_id = @branch AND series = @series AND fiscal_year = @fy
                FOR UPDATE
                """;
            var p1 = command.CreateParameter(); p1.ParameterName = "org"; p1.Value = orgId; command.Parameters.Add(p1);
            var p2 = command.CreateParameter(); p2.ParameterName = "branch"; p2.Value = branchId; command.Parameters.Add(p2);
            var p3 = command.CreateParameter(); p3.ParameterName = "series"; p3.Value = series; command.Parameters.Add(p3);
            var p4 = command.CreateParameter(); p4.ParameterName = "fy"; p4.Value = fiscalYear; command.Parameters.Add(p4);
            await command.ExecuteScalarAsync(cancellationToken);
        }
        return await _db.Set<InvoiceChainHead>().SingleAsync(h => h.OrgId == orgId && h.BranchId == branchId && h.Series == series && h.FiscalYear == fiscalYear, cancellationToken);
    }

    private async Task<Guid> ResolveBranchAsync(Guid? requestedBranchId, StoreSnapshot snapshot, CancellationToken cancellationToken)
    {
        var branchId = requestedBranchId ?? _currentUser.BranchId ?? snapshot.DefaultBranchId
            ?? throw new DomainException(ErrorCodes.ValidationFailed, "No branch is configured. Complete setup first.", 422);
        if (_currentUser.BranchId.HasValue && branchId != _currentUser.BranchId.Value && !_currentUser.HasPermission(Permissions.AdminManage))
            throw DomainException.Forbidden("You can only post documents for your assigned branch.");
        if (!await _branches.ExistsAsync(branchId, cancellationToken))
            throw DomainException.Validation("Branch does not exist or is inactive.");
        return branchId;
    }

    private void RequireAuthenticated()
    {
        if (!_currentUser.IsAuthenticated || _currentUser.OrgId is null)
            throw new DomainException(ErrorCodes.Unauthenticated, "Authentication is required.", 401);
    }

    private void EnsureActiveTransaction()
    {
        if (_db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Invoice posting must run inside a database transaction.");
    }

    private static string BuildInvoiceRequestHash(PostInvoiceInput input, Guid branchId, string source)
    {
        static CanonicalNode Raw(decimal value) => new CanonicalNumber(value.ToString(CultureInfo.InvariantCulture));
        var lines = (input.Lines ?? Array.Empty<InvoiceLineInput>()).Select(l => CanonicalNode.Object(
            ("productId", l.ProductId.HasValue ? CanonicalNode.String(l.ProductId.Value.ToString("D")) : CanonicalNode.Null),
            ("description", CanonicalNode.String(l.Description)),
            ("quantity", Raw(l.Quantity)),
            ("unitPrice", Raw(l.UnitPrice)),
            ("discountAmount", Raw(l.DiscountAmount)),
            ("vatRate", Raw(l.VatRate)),
            ("unitName", CanonicalNode.String(l.UnitName)),
            ("sku", CanonicalNode.String(l.Sku))
        )).ToList();
        var payments = (input.Payments ?? Array.Empty<PaymentInput>()).Select(p => CanonicalNode.Object(
            ("method", CanonicalNode.String(p.Method)),
            ("amount", Raw(p.Amount)),
            ("reference", CanonicalNode.String(p.Reference))
        )).ToList();
        var node = CanonicalNode.Object(
            ("branchId", CanonicalNode.String(branchId.ToString("D"))),
            ("series", CanonicalNode.String(input.Series)),
            ("documentNumber", CanonicalNode.String(input.DocumentNumber)),
            ("occurredAtUtc", CanonicalNode.String(input.OccurredAtUtc?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))),
            ("customerId", input.CustomerId.HasValue ? CanonicalNode.String(input.CustomerId.Value.ToString("D")) : CanonicalNode.Null),
            ("warehouseId", input.WarehouseId.HasValue ? CanonicalNode.String(input.WarehouseId.Value.ToString("D")) : CanonicalNode.Null),
            ("lines", CanonicalNode.Array(lines)),
            ("payments", CanonicalNode.Array(payments)),
            ("notes", CanonicalNode.String(input.Notes)),
            ("source", CanonicalNode.String(source)),
            ("deviceId", input.DeviceId.HasValue ? CanonicalNode.String(input.DeviceId.Value.ToString("D")) : CanonicalNode.Null),
            ("allowOversell", CanonicalNode.Bool(input.AllowOversell)),
            ("preferInclusivePricing", CanonicalNode.Bool(input.PreferInclusivePricing)),
            ("numberBlockId", input.NumberBlockId.HasValue ? CanonicalNode.String(input.NumberBlockId.Value.ToString("D")) : CanonicalNode.Null)
        );
        return CanonicalJson.Sha256Hex(node.ToUtf8Bytes());
    }

    private static string BuildCreditNoteRequestHash(PostCreditNoteInput input)
    {
        static CanonicalNode Raw(decimal value) => new CanonicalNumber(value.ToString(CultureInfo.InvariantCulture));
        var lines = (input.Lines ?? Array.Empty<CreditNoteLineInput>()).Select(l => CanonicalNode.Object(
            ("originalInvoiceLineId", l.OriginalInvoiceLineId.HasValue ? CanonicalNode.String(l.OriginalInvoiceLineId.Value.ToString("D")) : CanonicalNode.Null),
            ("productId", l.ProductId.HasValue ? CanonicalNode.String(l.ProductId.Value.ToString("D")) : CanonicalNode.Null),
            ("description", CanonicalNode.String(l.Description)),
            ("quantity", Raw(l.Quantity)),
            ("unitPrice", Raw(l.UnitPrice)),
            ("discountAmount", Raw(l.DiscountAmount)),
            ("vatRate", Raw(l.VatRate))
        )).ToList();
        var node = CanonicalNode.Object(
            ("invoiceId", CanonicalNode.String(input.InvoiceId.ToString("D"))),
            ("occurredAtUtc", CanonicalNode.String(input.OccurredAtUtc?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))),
            ("lines", CanonicalNode.Array(lines)),
            ("reason", CanonicalNode.String(input.Reason)),
            ("restock", CanonicalNode.Bool(input.Restock))
        );
        return CanonicalJson.Sha256Hex(node.ToUtf8Bytes());
    }

    private sealed record ComputedLine(
        int LineNumber,
        Guid? ProductId,
        ProductSnapshot? Product,
        string? Sku,
        string Description,
        string? UnitName,
        decimal Quantity,
        decimal UnitPrice,
        decimal DiscountAmount,
        decimal VatRate,
        TaxCalculationResult Tax);

    private sealed record ComputedCreditLine(InvoiceLine Original, decimal Quantity, decimal Discount, decimal Taxable, decimal Vat, decimal Total);
}
