using Ims.Shared.Documents;

namespace Ims.Modules.Accounting;

public sealed record AccountDto(Guid Id, string Code, string Name, string Type, bool IsActive);

public sealed record JournalLineDto(Guid AccountId, string AccountCode, string AccountName, decimal Debit, decimal Credit, string? Memo);

public sealed record JournalEntryDto(
    Guid Id,
    Guid BranchId,
    string DocumentNumber,
    string Series,
    string FiscalYear,
    DateTimeOffset OccurredAtUtc,
    DateTimeOffset PostedAtUtc,
    string BsDate,
    string SourceType,
    Guid? SourceId,
    string Narration,
    decimal TotalDebit,
    decimal TotalCredit,
    IReadOnlyList<JournalLineDto> Lines);

public sealed record PagedJournalEntriesDto(IReadOnlyList<JournalEntryDto> Items, int Page, int PageSize, int TotalCount, int TotalPages);

public sealed record TrialBalanceLineDto(string AccountCode, string AccountName, string AccountType, decimal Debit, decimal Credit, decimal Balance);

public sealed record TrialBalanceDto(DateTimeOffset? FromUtc, DateTimeOffset? ToUtc, IReadOnlyList<TrialBalanceLineDto> Lines, decimal TotalDebit, decimal TotalCredit);

public sealed record JournalLineInput(Guid AccountId, decimal Debit, decimal Credit, string? Memo);

public sealed record PostManualJournalRequest(
    Guid? BranchId,
    DateTimeOffset? OccurredAtUtc,
    string Narration,
    IReadOnlyList<JournalLineInput> Lines);

public static class AccountingConstants
{
    public const string JournalSeries = "JV";
}
