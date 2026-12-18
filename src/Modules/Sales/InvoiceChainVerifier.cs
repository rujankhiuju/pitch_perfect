using Ims.Shared.Contracts;
using Ims.Shared.Documents;
using Ims.Shared.Errors;
using Ims.Shared.Security;
using Microsoft.EntityFrameworkCore;

namespace Ims.Modules.Sales;

public sealed class InvoiceChainVerifier : IInvoiceChainVerifier
{
    private readonly DbContext _db;
    private readonly ICurrentUser _currentUser;

    public InvoiceChainVerifier(DbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<ChainVerificationResult> VerifyAsync(Guid branchId, string series, string fiscalYear, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated) throw new DomainException(ErrorCodes.Unauthenticated, "Authentication is required.", 401);
        if (!_currentUser.HasPermission(Permissions.SalesRead) && !_currentUser.HasPermission(Permissions.AccountingRead))
            throw DomainException.Forbidden();
        if (_currentUser.BranchId.HasValue && _currentUser.BranchId != branchId && !_currentUser.HasPermission(Permissions.AdminManage))
            throw DomainException.Forbidden("You can only verify chains for your assigned branch.");
        if (!DocumentNumberFormatter.IsValidSeries(series))
            throw DomainException.Validation("Series is invalid.");

        var invoices = await _db.Set<Invoice>().AsNoTracking()
            .Where(i => i.BranchId == branchId && i.Series == series && i.FiscalYear == fiscalYear)
            .OrderBy(i => i.ChainSequence)
            .ToListAsync(cancellationToken);
        if (invoices.Count == 0)
            return new ChainVerificationResult(branchId, series, fiscalYear, 0, true, null);

        var invoiceIds = invoices.Select(i => i.Id).ToList();
        var lines = await _db.Set<InvoiceLine>().AsNoTracking().Where(l => invoiceIds.Contains(l.InvoiceId)).ToListAsync(cancellationToken);
        var payments = await _db.Set<Payment>().AsNoTracking().Where(p => invoiceIds.Contains(p.InvoiceId)).ToListAsync(cancellationToken);
        var linesByInvoice = lines.GroupBy(l => l.InvoiceId).ToDictionary(g => g.Key, g => (IReadOnlyList<InvoiceLine>)g.ToList());
        var paymentsByInvoice = payments.GroupBy(p => p.InvoiceId).ToDictionary(g => g.Key, g => (IReadOnlyList<Payment>)g.ToList());

        var expectedPrev = InvoiceCanonicalizer.GenesisPrevHash;
        var expectedSequence = 1;
        foreach (var invoice in invoices)
        {
            var invLines = linesByInvoice.TryGetValue(invoice.Id, out var l) ? l : Array.Empty<InvoiceLine>();
            var invPayments = paymentsByInvoice.TryGetValue(invoice.Id, out var p) ? p : Array.Empty<Payment>();

            if (invoice.ChainSequence != expectedSequence)
            {
                return Broken(invoice, invoices.Count, "chain_sequence_gap", expectedSequence.ToString(), invoice.ChainSequence.ToString());
            }
            if (!string.Equals(invoice.PrevHash, expectedPrev, StringComparison.Ordinal))
            {
                return Broken(invoice, invoices.Count, "prev_hash_mismatch", expectedPrev, invoice.PrevHash);
            }
            var recomputed = InvoiceCanonicalizer.BuildInvoiceHash(invoice, invLines, invPayments);
            if (!string.Equals(recomputed, invoice.InvoiceHash, StringComparison.Ordinal))
            {
                return Broken(invoice, invoices.Count, "invoice_hash_mismatch", recomputed, invoice.InvoiceHash);
            }
            expectedPrev = invoice.InvoiceHash;
            expectedSequence++;
        }

        var head = await _db.Set<InvoiceChainHead>().AsNoTracking()
            .SingleOrDefaultAsync(h => h.OrgId == invoices[0].OrgId && h.BranchId == branchId && h.Series == series && h.FiscalYear == fiscalYear, cancellationToken);
        if (head is not null && !string.Equals(head.LastHash, expectedPrev, StringComparison.Ordinal))
        {
            var last = invoices[^1];
            return new ChainVerificationResult(branchId, series, fiscalYear, invoices.Count, false,
                new ChainVerificationIssue(last.Id, last.DocumentNumber, last.ChainSequence, "chain_head_mismatch", expectedPrev, head.LastHash));
        }

        return new ChainVerificationResult(branchId, series, fiscalYear, invoices.Count, true, null);
    }

    private static ChainVerificationResult Broken(Invoice invoice, int checkedCount, string reason, string expected, string actual) =>
        new(invoice.BranchId, invoice.Series, invoice.FiscalYear, checkedCount, false,
            new ChainVerificationIssue(invoice.Id, invoice.DocumentNumber, invoice.ChainSequence, reason, expected, actual));
}
