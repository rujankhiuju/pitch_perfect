using System.Data;
using System.Data.Common;
using Ims.Shared.Contracts;
using Ims.Shared.Documents;
using Ims.Shared.Errors;
using Ims.Shared.Security;
using Ims.Shared.Time;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Ims.Modules.Sales;

public sealed class InvoiceNumberService : IInvoiceNumberService
{
    private readonly DbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly INepaliCalendar _calendar;
    private readonly IStoreSettingsProvider _settings;
    private readonly IBranchDirectory _branches;

    public InvoiceNumberService(
        DbContext db,
        ICurrentUser currentUser,
        IClock clock,
        INepaliCalendar calendar,
        IStoreSettingsProvider settings,
        IBranchDirectory branches)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _calendar = calendar;
        _settings = settings;
        _branches = branches;
    }

    public async Task<AllocatedInvoiceNumber> AllocateNextAsync(string? series, Guid? branchId, DateTimeOffset occurredAtUtc, CancellationToken cancellationToken = default)
    {
        var orgId = RequireOrgId();
        EnsureActiveTransaction();
        var resolvedBranch = await ResolveBranchAsync(branchId, cancellationToken);
        var resolvedSeries = await ResolveSeriesAsync(series, cancellationToken);
        var fiscalYear = _calendar.GetFiscalYear(occurredAtUtc.ToUniversalTime()).ToString();
        var sequence = await AllocateRangeAsync(orgId, resolvedBranch, resolvedSeries, fiscalYear, 1, cancellationToken);
        return new AllocatedInvoiceNumber(resolvedBranch, resolvedSeries, fiscalYear, sequence, DocumentNumberFormatter.Format(resolvedSeries, fiscalYear, sequence));
    }

    public async Task<ReservedNumberBlock> ReserveBlockAsync(AllocateNumberBlockInput input, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated) throw new DomainException(ErrorCodes.Unauthenticated, "Authentication is required.", 401);
        if (!_currentUser.HasPermission(Permissions.SyncManage) && !_currentUser.HasPermission(Permissions.SalesSell))
            throw DomainException.Forbidden();
        if (input is null) throw DomainException.Validation("Block request is required.");
        if (input.Count is < 1 or > 1000) throw DomainException.Validation("Block size must be between 1 and 1000.");
        if (input.TtlHours is < 1 or > 168) throw DomainException.Validation("Block TTL must be between 1 and 168 hours.");
        EnsureActiveTransaction();

        var orgId = RequireOrgId();
        var branchId = await ResolveBranchAsync(input.BranchId, cancellationToken);
        var series = await ResolveSeriesAsync(input.Series, cancellationToken);
        var now = _clock.UtcNow;
        var fiscalYear = _calendar.GetFiscalYear(now).ToString();
        var start = await AllocateRangeAsync(orgId, branchId, series, fiscalYear, input.Count, cancellationToken);
        var end = start + input.Count - 1;
        var block = new OfflineNumberBlock
        {
            OrgId = orgId,
            BranchId = branchId,
            Series = series,
            FiscalYear = fiscalYear,
            StartSequence = start,
            EndSequence = end,
            DeviceId = _currentUser.DeviceId,
            UserId = _currentUser.UserId,
            Status = OfflineBlockStatuses.Active,
            ExpiresAtUtc = now.AddHours(input.TtlHours),
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.Set<OfflineNumberBlock>().Add(block);
        await _db.SaveChangesAsync(cancellationToken);

        var numbers = new List<string>(input.Count);
        for (var seq = start; seq <= end; seq++)
            numbers.Add(DocumentNumberFormatter.Format(series, fiscalYear, seq));
        return new ReservedNumberBlock(block.Id, branchId, series, fiscalYear, start, end, numbers, block.ExpiresAtUtc);
    }

    public async Task ValidateOfflineNumberAsync(Guid branchId, string series, string fiscalYear, string documentNumber, Guid? blockId, CancellationToken cancellationToken = default)
    {
        var orgId = RequireOrgId();
        EnsureActiveTransaction();
        if (!DocumentNumberFormatter.TryParse(documentNumber, out var parsedSeries, out var parsedFy, out var sequence))
            throw new DomainException(ErrorCodes.InvalidDocumentNumber, $"Document number '{documentNumber}' is not valid.", 422);
        if (!string.Equals(parsedSeries, series, StringComparison.Ordinal) || !string.Equals(parsedFy, fiscalYear, StringComparison.Ordinal))
            throw new DomainException(ErrorCodes.InvalidDocumentNumber, "Document number does not match the requested series/fiscal year.", 422);

        var connection = _db.Database.GetDbConnection();
        var transaction = _db.Database.CurrentTransaction!;
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose) await connection.OpenAsync(cancellationToken);
        Guid? lockedId;
        try
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction.GetDbTransaction();
            command.CommandText = """
                SELECT id FROM sales.offline_number_blocks
                WHERE org_id = @org AND branch_id = @branch AND series = @series AND fiscal_year = @fy
                  AND start_sequence <= @seq AND end_sequence >= @seq
                  AND (@blockId IS NULL OR id = @blockId)
                ORDER BY created_at DESC
                LIMIT 1
                FOR UPDATE
                """;
            AddParameter(command, "org", orgId);
            AddParameter(command, "branch", branchId);
            AddParameter(command, "series", series);
            AddParameter(command, "fy", fiscalYear);
            AddParameter(command, "seq", sequence);
            AddParameter(command, "blockId", (object?)blockId ?? DBNull.Value);
            var result = await command.ExecuteScalarAsync(cancellationToken);
            lockedId = result is Guid g ? g : null;
        }
        finally
        {
            if (shouldClose) await connection.CloseAsync();
        }

        if (lockedId is null)
            throw new DomainException(ErrorCodes.InvalidDocumentNumber, $"Document number '{documentNumber}' is not part of a reserved offline block for this branch/series/fiscal year.", 422);

        var block = await _db.Set<OfflineNumberBlock>().SingleAsync(b => b.Id == lockedId.Value, cancellationToken);
        if (block.Status != OfflineBlockStatuses.Active)
            throw new DomainException(ErrorCodes.InvalidDocumentNumber, $"The reserved number block for '{documentNumber}' is {block.Status} and cannot be used.", 409);
        if (block.ExpiresAtUtc <= _clock.UtcNow)
            throw new DomainException(ErrorCodes.InvalidDocumentNumber, $"The reserved number block for '{documentNumber}' expired at {block.ExpiresAtUtc:O}. Unused numbers are cancelled, not reused.", 409);

        var cancelled = await _db.Set<OfflineNumberCancellation>().AnyAsync(c =>
            c.OrgId == orgId && c.BranchId == branchId && c.Series == series && c.FiscalYear == fiscalYear && c.Sequence == sequence, cancellationToken);
        if (cancelled)
            throw new DomainException(ErrorCodes.InvalidDocumentNumber, $"Document number '{documentNumber}' was cancelled and can never be reused.", 409);

        var used = await _db.Set<Invoice>().AnyAsync(i =>
            i.OrgId == orgId && i.BranchId == branchId && i.Series == series && i.FiscalYear == fiscalYear && i.DocumentNumber == documentNumber, cancellationToken);
        if (used)
            throw new DomainException(ErrorCodes.InvalidDocumentNumber, $"Document number '{documentNumber}' has already been used.", 409);
    }

    public async Task CancelExpiredBlocksAsync(CancellationToken cancellationToken = default)
    {
        var orgId = RequireOrgId();
        EnsureActiveTransaction();
        var now = _clock.UtcNow;
        var expired = await _db.Set<OfflineNumberBlock>()
            .Where(b => b.OrgId == orgId && b.Status == OfflineBlockStatuses.Active && b.ExpiresAtUtc <= now)
            .OrderBy(b => b.ExpiresAtUtc)
            .ToListAsync(cancellationToken);
        if (expired.Count == 0) return;

        foreach (var block in expired)
        {
            var used = await _db.Set<Invoice>().AsNoTracking()
                .Where(i => i.OrgId == orgId && i.BranchId == block.BranchId && i.Series == block.Series && i.FiscalYear == block.FiscalYear
                            && i.Sequence >= block.StartSequence && i.Sequence <= block.EndSequence)
                .Select(i => i.Sequence)
                .ToListAsync(cancellationToken);
            var usedSet = used.ToHashSet();
            for (var seq = block.StartSequence; seq <= block.EndSequence; seq++)
            {
                if (usedSet.Contains(seq)) continue;
                _db.Set<OfflineNumberCancellation>().Add(new OfflineNumberCancellation
                {
                    OrgId = orgId,
                    BranchId = block.BranchId,
                    BlockId = block.Id,
                    Series = block.Series,
                    FiscalYear = block.FiscalYear,
                    Sequence = seq,
                    Number = DocumentNumberFormatter.Format(block.Series, block.FiscalYear, seq),
                    Reason = "block_expired",
                    CancelledAtUtc = now
                });
            }
            block.Status = OfflineBlockStatuses.Expired;
            block.CancelledAtUtc = now;
            block.UpdatedAt = now;
        }
        await _db.SaveChangesAsync(cancellationToken);
    }

    private async Task<long> AllocateRangeAsync(Guid orgId, Guid branchId, string series, string fiscalYear, int count, CancellationToken cancellationToken)
    {
        var connection = _db.Database.GetDbConnection();
        var transaction = _db.Database.CurrentTransaction!;
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose) await connection.OpenAsync(cancellationToken);
        Guid id;
        var now = _clock.UtcNow;
        try
        {
            await using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction.GetDbTransaction();
                insert.CommandText = """
                    INSERT INTO sales.doc_series (id, org_id, branch_id, series, fiscal_year, next_number, created_at, updated_at)
                    VALUES (@id, @org, @branch, @series, @fy, 1, @now, @now)
                    ON CONFLICT (org_id, branch_id, series, fiscal_year) DO NOTHING
                    """;
                AddParameter(insert, "id", Guid.NewGuid());
                AddParameter(insert, "org", orgId);
                AddParameter(insert, "branch", branchId);
                AddParameter(insert, "series", series);
                AddParameter(insert, "fy", fiscalYear);
                AddParameter(insert, "now", now);
                await insert.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var lockCommand = connection.CreateCommand())
            {
                lockCommand.Transaction = transaction.GetDbTransaction();
                lockCommand.CommandText = """
                    SELECT id FROM sales.doc_series
                    WHERE org_id = @org AND branch_id = @branch AND series = @series AND fiscal_year = @fy
                    FOR UPDATE
                    """;
                AddParameter(lockCommand, "org", orgId);
                AddParameter(lockCommand, "branch", branchId);
                AddParameter(lockCommand, "series", series);
                AddParameter(lockCommand, "fy", fiscalYear);
                var result = await lockCommand.ExecuteScalarAsync(cancellationToken);
                if (result is not Guid locked) throw new InvalidOperationException("Failed to lock doc_series row.");
                id = locked;
            }
        }
        finally
        {
            if (shouldClose) await connection.CloseAsync();
        }

        var row = await _db.Set<DocSeries>().SingleAsync(d => d.Id == id, cancellationToken);
        var start = row.NextNumber;
        row.NextNumber = start + count;
        row.UpdatedAt = now;
        return start;
    }

    private async Task<Guid> ResolveBranchAsync(Guid? branchId, CancellationToken cancellationToken)
    {
        var branch = branchId ?? _currentUser.BranchId ?? await _branches.GetDefaultBranchIdAsync(cancellationToken)
            ?? throw new DomainException(ErrorCodes.ValidationFailed, "No branch is configured. Complete setup first.", 422);
        if (!await _branches.ExistsAsync(branch, cancellationToken))
            throw new DomainException(ErrorCodes.ValidationFailed, "Branch does not exist or is inactive.", 422);
        return branch;
    }

    private async Task<string> ResolveSeriesAsync(string? series, CancellationToken cancellationToken)
    {
        string candidate;
        if (!string.IsNullOrWhiteSpace(series)) candidate = series.Trim().ToUpperInvariant();
        else
        {
            var snapshot = await _settings.GetSnapshotAsync(cancellationToken);
            candidate = snapshot.Preferences.DefaultInvoiceSeries;
        }
        if (!DocumentNumberFormatter.IsValidSeries(candidate))
            throw DomainException.Validation("Document series must be 1-10 uppercase letters or digits.");
        return candidate;
    }

    private void EnsureActiveTransaction()
    {
        if (_db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Document numbering must run inside a database transaction.");
    }

    private static void AddParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private Guid RequireOrgId() => _currentUser.OrgId ?? throw new DomainException(ErrorCodes.Unauthenticated, "Authentication is required.", 401);
}
