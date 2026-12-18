using Ims.Shared.Contracts;
using Ims.Shared.Events;
using Ims.Shared.Money;

namespace Ims.Modules.Accounting;

internal static class AccountingPostingRules
{
    public static string PaymentAccount(string method)
    {
        var normalized = (method ?? string.Empty).Trim().ToLowerInvariant();
        return normalized == "cash" ? SystemAccounts.Cash : SystemAccounts.Bank;
    }

    public static void AppendPaymentDebits(
        List<(string AccountCode, decimal Debit, decimal Credit, string? Memo)> lines,
        IReadOnlyList<InvoicePostedPaymentLine> payments,
        decimal totalAmount,
        decimal paidAmount,
        string memo)
    {
        var remaining = totalAmount;
        foreach (var payment in payments)
        {
            var applied = Math.Min(remaining, MoneyMath.RoundMoney(payment.Amount));
            if (applied <= 0m) continue;
            lines.Add((PaymentAccount(payment.Method), applied, 0m, $"{memo} ({payment.Method})"));
            remaining = MoneyMath.RoundMoney(remaining - applied);
        }
        if (remaining > 0m)
            lines.Add((SystemAccounts.AccountsReceivable, remaining, 0m, $"{memo} (credit)"));
    }
}

public sealed class InvoiceAccountingHandler : IDomainEventHandler<InvoicePostedEvent>
{
    private readonly AccountingService _accounting;

    public InvoiceAccountingHandler(AccountingService accounting) => _accounting = accounting;

    public async Task HandleAsync(InvoicePostedEvent e, CancellationToken cancellationToken = default)
    {
        if (e.TotalAmount <= 0m) return;
        var lines = new List<(string AccountCode, decimal Debit, decimal Credit, string? Memo)>();
        AccountingPostingRules.AppendPaymentDebits(lines, e.Payments, e.TotalAmount, e.PaidAmount, $"Invoice {e.DocumentNumber}");
        if (e.TaxableAmount > 0m)
            lines.Add((SystemAccounts.SalesRevenue, 0m, e.TaxableAmount, $"Invoice {e.DocumentNumber} taxable sales"));
        if (e.VatAmount > 0m)
            lines.Add((SystemAccounts.VatPayable, 0m, e.VatAmount, $"Invoice {e.DocumentNumber} output VAT"));
        if (lines.Count < 2) return;
        await _accounting.RecordJournalAsync(
            e.OrgId, e.BranchId, e.OccurredAtUtc, AccountingConstants.JournalSeries,
            "invoice", e.InvoiceId, $"Sales invoice {e.DocumentNumber}", lines, cancellationToken);
    }
}

public sealed class CreditNoteAccountingHandler : IDomainEventHandler<CreditNotePostedEvent>
{
    private readonly AccountingService _accounting;

    public CreditNoteAccountingHandler(AccountingService accounting) => _accounting = accounting;

    public async Task HandleAsync(CreditNotePostedEvent e, CancellationToken cancellationToken = default)
    {
        if (e.TotalAmount <= 0m) return;
        var lines = new List<(string AccountCode, decimal Debit, decimal Credit, string? Memo)>();
        if (e.TaxableAmount > 0m)
            lines.Add((SystemAccounts.SalesReturns, e.TaxableAmount, 0m, $"Credit note {e.DocumentNumber} sales return"));
        if (e.VatAmount > 0m)
            lines.Add((SystemAccounts.VatPayable, e.VatAmount, 0m, $"Credit note {e.DocumentNumber} output VAT reversal"));
        lines.Add((SystemAccounts.AccountsReceivable, 0m, e.TotalAmount, $"Credit note {e.DocumentNumber} receivable reduction"));
        await _accounting.RecordJournalAsync(
            e.OrgId, e.BranchId, e.OccurredAtUtc, AccountingConstants.JournalSeries,
            "credit_note", e.CreditNoteId, $"Credit note {e.DocumentNumber}", lines, cancellationToken);
    }
}

public sealed class PurchaseBillAccountingHandler : IDomainEventHandler<PurchaseBillPostedEvent>
{
    private readonly AccountingService _accounting;

    public PurchaseBillAccountingHandler(AccountingService accounting) => _accounting = accounting;

    public async Task HandleAsync(PurchaseBillPostedEvent e, CancellationToken cancellationToken = default)
    {
        if (e.TotalAmount <= 0m) return;
        var lines = new List<(string AccountCode, decimal Debit, decimal Credit, string? Memo)>();
        if (e.TaxableAmount > 0m)
            lines.Add((SystemAccounts.Purchases, e.TaxableAmount, 0m, $"Purchase bill {e.DocumentNumber}"));
        if (e.VatAmount > 0m)
            lines.Add((SystemAccounts.InputVat, e.VatAmount, 0m, $"Purchase bill {e.DocumentNumber} input VAT"));
        var remaining = e.TotalAmount;
        foreach (var payment in e.Payments)
        {
            var applied = Math.Min(remaining, MoneyMath.RoundMoney(payment.Amount));
            if (applied <= 0m) continue;
            lines.Add((AccountingPostingRules.PaymentAccount(payment.Method), 0m, applied, $"Purchase bill {e.DocumentNumber} ({payment.Method})"));
            remaining = MoneyMath.RoundMoney(remaining - applied);
        }
        if (remaining > 0m)
            lines.Add((SystemAccounts.AccountsPayable, 0m, remaining, $"Purchase bill {e.DocumentNumber} payable"));
        await _accounting.RecordJournalAsync(
            e.OrgId, e.BranchId, e.OccurredAtUtc, AccountingConstants.JournalSeries,
            "purchase_bill", e.BillId, $"Purchase bill {e.DocumentNumber}", lines, cancellationToken);
    }
}
