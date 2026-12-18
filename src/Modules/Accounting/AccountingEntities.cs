using Ims.Shared.Primitives;

namespace Ims.Modules.Accounting;

public static class AccountTypes
{
    public const string Asset = "asset";
    public const string Liability = "liability";
    public const string Equity = "equity";
    public const string Income = "income";
    public const string Expense = "expense";
}

public static class SystemAccounts
{
    public const string Cash = "1000";
    public const string Bank = "1010";
    public const string AccountsReceivable = "1100";
    public const string InputVat = "1200";
    public const string AccountsPayable = "2000";
    public const string VatPayable = "2100";
    public const string SalesRevenue = "4000";
    public const string SalesReturns = "4100";
    public const string Purchases = "5000";
}

public sealed class Account : TenantEntity, IHasTimestamps
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = AccountTypes.Asset;
    public bool IsSystem { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Posted journal. UPDATE and DELETE are blocked by a database trigger (corrections are new journals).</summary>
public sealed class JournalEntry : BranchEntity, IHasTimestamps
{
    public string Series { get; set; } = string.Empty;
    public string FiscalYear { get; set; } = string.Empty;
    public string DocumentNumber { get; set; } = string.Empty;
    public long Sequence { get; set; }
    public DateTimeOffset OccurredAtUtc { get; set; }
    public DateTimeOffset PostedAtUtc { get; set; }
    public string BsDate { get; set; } = string.Empty;
    public string SourceType { get; set; } = "manual";
    public Guid? SourceId { get; set; }
    public string Narration { get; set; } = string.Empty;
    public decimal TotalDebit { get; set; }
    public decimal TotalCredit { get; set; }
    public string Status { get; set; } = "posted";
    public Guid? CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Append-only journal line. UPDATE and DELETE are blocked by a database trigger.</summary>
public sealed class JournalLine : BranchEntity
{
    public Guid JournalEntryId { get; set; }
    public Guid AccountId { get; set; }
    public decimal Debit { get; set; }
    public decimal Credit { get; set; }
    public string? Memo { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
