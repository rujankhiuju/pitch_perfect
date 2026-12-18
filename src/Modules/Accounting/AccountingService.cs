using System.Data;
using System.Data.Common;
using Ims.Shared.Contracts;
using Ims.Shared.Errors;
using Ims.Shared.Money;
using Ims.Shared.Pagination;
using Ims.Shared.Security;
using Ims.Shared.Time;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Ims.Modules.Accounting;

public sealed class AccountingService
{
    private readonly DbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly INepaliCalendar _calendar;
    private readonly IInvoiceNumberService _numbers;

    public AccountingService(
        DbContext db,
        ICurrentUser currentUser,
        IClock clock,
        INepaliCalendar calendar,
        IInvoiceNumberService numbers)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _calendar = calendar;
        _numbers = numbers;
    }

    public async Task<IReadOnlyDictionary<string, Account>> EnsureSystemAccountsAsync(Guid orgId, CancellationToken cancellationToken = default)
    {
        var definitions = new (string Code, string Name, string Type)[]
        {
            (SystemAccounts.Cash, "Cash", AccountTypes.Asset),
            (SystemAccounts.Bank, "Bank", AccountTypes.Asset),
            (SystemAccounts.AccountsReceivable, "Accounts Receivable", AccountTypes.Asset),
            (SystemAccounts.InputVat, "Input VAT Receivable", AccountTypes.Asset),
            (SystemAccounts.AccountsPayable, "Accounts Payable", AccountTypes.Liability),
            (SystemAccounts.VatPayable, "VAT Payable", AccountTypes.Liability),
            (SystemAccounts.SalesRevenue, "Sales Revenue", AccountTypes.Income),
            (SystemAccounts.SalesReturns, "Sales Returns", AccountTypes.Income),
            (SystemAccounts.Purchases, "Purchases", AccountTypes.Expense)
        };

        if (_db.Database.CurrentTransaction is not null)
        {
            var connection = _db.Database.GetDbConnection();
            var shouldClose = connection.State != ConnectionState.Open;
            if (shouldClose) await connection.OpenAsync(cancellationToken);
            try
            {
                var now = _clock.UtcNow;
                foreach (var d in definitions)
                {
                    await using var command = connection.CreateCommand();
                    command.Transaction = _db.Database.CurrentTransaction.GetDbTransaction();
                    command.CommandText = """
                        INSERT INTO accounting.accounts (id, org_id, code, name, type, is_system, is_active, created_at, updated_at)
                        VALUES (@id, @org, @code, @name, @type, true, true, @now, @now)
                        ON CONFLICT (org_id, code) DO NOTHING
                        """;
                    AddParameter(command, "id", Guid.NewGuid());
                    AddParameter(command, "org", orgId);
                    AddParameter(command, "code", d.Code);
                    AddParameter(command, "name", d.Name);
                    AddParameter(command, "type", d.Type);
                    AddParameter(command, "now", now);
                    await command.ExecuteNonQueryAsync(cancellationToken);
                }
            }
            finally
            {
                if (shouldClose) await connection.CloseAsync();
            }
        }
        else
        {
            foreach (var d in definitions)
            {
                if (await _db.Set<Account>().AnyAsync(a => a.OrgId == orgId && a.Code == d.Code, cancellationToken)) continue;
                var now = _clock.UtcNow;
                _db.Set<Account>().Add(new Account
                {
                    OrgId = orgId,
                    Code = d.Code,
                    Name = d.Name,
                    Type = d.Type,
                    IsSystem = true,
                    IsActive = true,
                    CreatedAt = now,
                    UpdatedAt = now
                });
            }
            await _db.SaveChangesAsync(cancellationToken);
        }

        var accounts = await _db.Set<Account>().AsNoTracking().Where(a => a.OrgId == orgId).ToListAsync(cancellationToken);
        return accounts.ToDictionary(a => a.Code, StringComparer.Ordinal);
    }

    /// <summary>Records a balanced, immutable journal entry inside the caller's transaction.</summary>
    public async Task<JournalEntry> RecordJournalAsync(
        Guid orgId,
        Guid branchId,
        DateTimeOffset occurredAtUtc,
        string series,
        string sourceType,
        Guid? sourceId,
        string narration,
        IReadOnlyList<(string AccountCode, decimal Debit, decimal Credit, string? Memo)> lines,
        CancellationToken cancellationToken = default)
    {
        if (_db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Journal posting requires an active database transaction.");
        if (lines is null || lines.Count < 2)
            throw DomainException.Validation("A journal entry requires at least two lines.");
        var cleaned = new List<(string Code, decimal Debit, decimal Credit, string? Memo)>(lines.Count);
        decimal totalDebit = 0m, totalCredit = 0m;
        foreach (var line in lines)
        {
            var debit = MoneyMath.RoundMoney(line.Debit);
            var credit = MoneyMath.RoundMoney(line.Credit);
            if (line.Debit < 0m || line.Credit < 0m || !MoneyMath.HasMoneyScale(line.Debit) || !MoneyMath.HasMoneyScale(line.Credit))
                throw DomainException.Validation("Journal amounts must be non-negative with at most 2 decimal places.");
            if (debit == 0m && credit == 0m) continue;
            if (debit > 0m && credit > 0m)
                throw DomainException.Validation("A journal line cannot have both a debit and a credit amount.");
            totalDebit += debit;
            totalCredit += credit;
            cleaned.Add((line.AccountCode, debit, credit, line.Memo));
        }
        if (cleaned.Count < 2) throw DomainException.Validation("A journal entry requires at least two non-zero lines.");
        if (totalDebit != totalCredit)
            throw DomainException.Validation($"Journal entry is not balanced: debits {MoneyMath.FormatMoney(totalDebit)} != credits {MoneyMath.FormatMoney(totalCredit)}.");

        var accounts = await EnsureSystemAccountsAsync(orgId, cancellationToken);
        var now = _clock.UtcNow;
        var occurredAt = occurredAtUtc.ToUniversalTime();
        var allocated = await _numbers.AllocateNextAsync(series, branchId, occurredAt, cancellationToken);
        var entry = new JournalEntry
        {
            OrgId = orgId,
            BranchId = branchId,
            Series = allocated.Series,
            FiscalYear = allocated.FiscalYear,
            DocumentNumber = allocated.DocumentNumber,
            Sequence = allocated.Sequence,
            OccurredAtUtc = occurredAt,
            PostedAtUtc = now,
            BsDate = _calendar.FromUtc(occurredAt).ToString(),
            SourceType = sourceType,
            SourceId = sourceId,
            Narration = narration.Length > 500 ? narration[..500] : narration,
            TotalDebit = MoneyMath.RoundMoney(totalDebit),
            TotalCredit = MoneyMath.RoundMoney(totalCredit),
            Status = "posted",
            CreatedByUserId = _currentUser.UserId,
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.Set<JournalEntry>().Add(entry);
        foreach (var c in cleaned)
        {
            if (!accounts.TryGetValue(c.Code, out var account))
                throw new DomainException(ErrorCodes.InvalidState, $"System account {c.Code} is missing.", 500);
            _db.Set<JournalLine>().Add(new JournalLine
            {
                OrgId = orgId,
                BranchId = branchId,
                JournalEntryId = entry.Id,
                AccountId = account.Id,
                Debit = c.Debit,
                Credit = c.Credit,
                Memo = c.Memo,
                CreatedAt = now
            });
        }
        return entry;
    }

    public async Task<IReadOnlyList<AccountDto>> ListAccountsAsync(CancellationToken cancellationToken = default)
    {
        Require(Permissions.AccountingRead);
        var orgId = RequireOrgId();
        if (!await _db.Set<Account>().AnyAsync(a => a.OrgId == orgId, cancellationToken))
            return Array.Empty<AccountDto>();
        return await _db.Set<Account>().AsNoTracking()
            .OrderBy(a => a.Code)
            .Select(a => new AccountDto(a.Id, a.Code, a.Name, a.Type, a.IsActive))
            .ToListAsync(cancellationToken);
    }

    public async Task<PagedJournalEntriesDto> ListJournalsAsync(PageRequest page, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, string? sourceType, CancellationToken cancellationToken = default)
    {
        Require(Permissions.AccountingRead);
        var query = _db.Set<JournalEntry>().AsNoTracking().AsQueryable();
        if (_currentUser.BranchId.HasValue && !_currentUser.HasPermission(Permissions.AdminManage))
            query = query.Where(j => j.BranchId == _currentUser.BranchId.Value);
        if (fromUtc.HasValue) query = query.Where(j => j.OccurredAtUtc >= fromUtc.Value);
        if (toUtc.HasValue) query = query.Where(j => j.OccurredAtUtc <= toUtc.Value);
        if (!string.IsNullOrWhiteSpace(sourceType)) query = query.Where(j => j.SourceType == sourceType.Trim());
        var total = await query.CountAsync(cancellationToken);
        var entries = await query.OrderByDescending(j => j.OccurredAtUtc).ThenByDescending(j => j.PostedAtUtc)
            .Skip(page.Skip).Take(page.NormalizedPageSize).ToListAsync(cancellationToken);
        var ids = entries.Select(e => e.Id).ToList();
        var lines = await _db.Set<JournalLine>().AsNoTracking().Where(l => ids.Contains(l.JournalEntryId)).ToListAsync(cancellationToken);
        var accountIds = lines.Select(l => l.AccountId).Distinct().ToList();
        var accounts = await _db.Set<Account>().AsNoTracking().Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, cancellationToken);
        return new PagedJournalEntriesDto(
            entries.Select(e => ToDto(e, lines.Where(l => l.JournalEntryId == e.Id).ToList(), accounts)).ToList(),
            page.NormalizedPage, page.NormalizedPageSize, total, (int)Math.Ceiling(total / (double)page.NormalizedPageSize));
    }

    public async Task<JournalEntryDto> GetJournalAsync(Guid id, CancellationToken cancellationToken = default)
    {
        Require(Permissions.AccountingRead);
        var entry = await _db.Set<JournalEntry>().AsNoTracking().SingleOrDefaultAsync(j => j.Id == id, cancellationToken)
                    ?? throw DomainException.NotFound("Journal entry", id);
        var lines = await _db.Set<JournalLine>().AsNoTracking().Where(l => l.JournalEntryId == id).ToListAsync(cancellationToken);
        var accountIds = lines.Select(l => l.AccountId).Distinct().ToList();
        var accounts = await _db.Set<Account>().AsNoTracking().Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, cancellationToken);
        return ToDto(entry, lines, accounts);
    }

    public async Task<JournalEntryDto> PostManualJournalAsync(PostManualJournalRequest request, CancellationToken cancellationToken = default)
    {
        Require(Permissions.AdminManage);
        if (request is null) throw DomainException.Validation("Journal body is required.");
        if (_db.Database.CurrentTransaction is null) throw new InvalidOperationException("Journal posting requires an active transaction.");
        var narration = (request.Narration ?? string.Empty).Trim();
        if (narration.Length is < 1 or > 500) throw DomainException.Validation("Narration must be 1-500 characters.");
        if (request.Lines is null || request.Lines.Count < 2) throw DomainException.Validation("At least two journal lines are required.");
        var orgId = RequireOrgId();
        var branchId = request.BranchId ?? _currentUser.BranchId
            ?? throw DomainException.Validation("Branch is required.");
        var occurredAt = (request.OccurredAtUtc ?? _clock.UtcNow).ToUniversalTime();
        if (occurredAt > _clock.UtcNow.AddMinutes(5)) throw DomainException.Validation("Occurred-at timestamp cannot be in the future.");
        var accounts = await _db.Set<Account>().AsNoTracking().Where(a => a.OrgId == orgId).ToDictionaryAsync(a => a.Id, cancellationToken);
        var lines = new List<(string AccountCode, decimal Debit, decimal Credit, string? Memo)>();
        foreach (var line in request.Lines)
        {
            if (!accounts.TryGetValue(line.AccountId, out var account) || !account.IsActive)
                throw DomainException.Validation($"Account {line.AccountId} does not exist or is inactive.");
            if (line.Memo is { Length: > 300 }) throw DomainException.Validation("Line memo must be at most 300 characters.");
            lines.Add((account.Code, line.Debit, line.Credit, string.IsNullOrWhiteSpace(line.Memo) ? null : line.Memo.Trim()));
        }
        var entry = await RecordJournalAsync(orgId, branchId, occurredAt, AccountingConstants.JournalSeries, "manual", null, narration, lines, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
        var allLines = await _db.Set<JournalLine>().AsNoTracking().Where(l => l.JournalEntryId == entry.Id).ToListAsync(cancellationToken);
        return ToDto(entry, allLines, accounts);
    }

    public async Task<TrialBalanceDto> GetTrialBalanceAsync(DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken = default)
    {
        Require(Permissions.AccountingRead);
        var query = from l in _db.Set<JournalLine>().AsNoTracking()
                    join j in _db.Set<JournalEntry>().AsNoTracking() on l.JournalEntryId equals j.Id
                    join a in _db.Set<Account>().AsNoTracking() on l.AccountId equals a.Id
                    select new { l, j, a };
        if (_currentUser.BranchId.HasValue && !_currentUser.HasPermission(Permissions.AdminManage))
            query = query.Where(x => x.j.BranchId == _currentUser.BranchId.Value);
        if (fromUtc.HasValue) query = query.Where(x => x.j.OccurredAtUtc >= fromUtc.Value);
        if (toUtc.HasValue) query = query.Where(x => x.j.OccurredAtUtc <= toUtc.Value);
        var rows = await query.Select(x => new { x.a.Id, x.a.Code, x.a.Name, x.a.Type, x.l.Debit, x.l.Credit }).ToListAsync(cancellationToken);
        var grouped = rows.GroupBy(r => new { r.Id, r.Code, r.Name, r.Type })
            .Select(g =>
            {
                var debit = MoneyMath.RoundMoney(g.Sum(x => x.Debit));
                var credit = MoneyMath.RoundMoney(g.Sum(x => x.Credit));
                return new TrialBalanceLineDto(g.Key.Code, g.Key.Name, g.Key.Type, debit, credit, MoneyMath.RoundMoney(debit - credit));
            })
            .OrderBy(x => x.AccountCode, StringComparer.Ordinal)
            .ToList();
        return new TrialBalanceDto(fromUtc, toUtc, grouped, MoneyMath.RoundMoney(grouped.Sum(x => x.Debit)), MoneyMath.RoundMoney(grouped.Sum(x => x.Credit)));
    }

    private static JournalEntryDto ToDto(JournalEntry e, IReadOnlyList<JournalLine> lines, IReadOnlyDictionary<Guid, Account> accounts) => new(
        e.Id, e.BranchId, e.DocumentNumber, e.Series, e.FiscalYear, e.OccurredAtUtc, e.PostedAtUtc, e.BsDate,
        e.SourceType, e.SourceId, e.Narration, e.TotalDebit, e.TotalCredit,
        lines.OrderBy(l => l.Id).Select(l =>
        {
            accounts.TryGetValue(l.AccountId, out var account);
            return new JournalLineDto(l.AccountId, account?.Code ?? string.Empty, account?.Name ?? string.Empty, l.Debit, l.Credit, l.Memo);
        }).ToList());

    private Guid RequireOrgId() => _currentUser.OrgId ?? throw new DomainException(ErrorCodes.Unauthenticated, "Authentication is required.", 401);

    private void Require(string permission)
    {
        if (!_currentUser.IsAuthenticated) throw new DomainException(ErrorCodes.Unauthenticated, "Authentication is required.", 401);
        if (!_currentUser.HasPermission(permission)) throw DomainException.Forbidden();
    }

    private static void AddParameter(DbCommand command, string name, object value)
    {
        var p = command.CreateParameter();
        p.ParameterName = name;
        p.Value = value;
        command.Parameters.Add(p);
    }
}
