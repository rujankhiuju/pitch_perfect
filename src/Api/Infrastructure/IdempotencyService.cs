using System.Data;
using System.Data.Common;
using Ims.Shared.Idempotency;
using Ims.Shared.Time;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Ims.Api.Infrastructure;

public sealed class IdempotencyService : IIdempotencyService
{
    private readonly DbContext _db;
    private readonly IClock _clock;

    public IdempotencyService(DbContext db, IClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<IdempotencyCheck> BeginAsync(Guid orgId, string scope, string key, string requestHash, CancellationToken cancellationToken = default)
    {
        var transaction = _db.Database.CurrentTransaction
            ?? throw new InvalidOperationException("Idempotency checks must run inside the caller's transaction.");
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose) await connection.OpenAsync(cancellationToken);
        try
        {
            await using (var lockCommand = connection.CreateCommand())
            {
                lockCommand.Transaction = transaction.GetDbTransaction();
                lockCommand.CommandText = "SELECT pg_advisory_xact_lock(hashtextextended(@lockKey, 0))";
                var p = lockCommand.CreateParameter();
                p.ParameterName = "lockKey";
                p.Value = $"{orgId:N}:{scope}:{key}";
                lockCommand.Parameters.Add(p);
                await lockCommand.ExecuteScalarAsync(cancellationToken);
            }
        }
        finally
        {
            if (shouldClose) await connection.CloseAsync();
        }

        var existing = await _db.Set<IdempotencyKey>().AsNoTracking()
            .SingleOrDefaultAsync(k => k.OrgId == orgId && k.Scope == scope && k.Key == key, cancellationToken);
        if (existing is null) return new IdempotencyCheck(IdempotencyOutcome.Proceed, null);
        if (!string.Equals(existing.RequestHash, requestHash, StringComparison.Ordinal))
            return new IdempotencyCheck(IdempotencyOutcome.Conflict, null);
        return new IdempotencyCheck(IdempotencyOutcome.Replay, existing.ResponseRef);
    }

    public Task RecordAsync(Guid orgId, string scope, string key, string requestHash, string responseRef, CancellationToken cancellationToken = default)
    {
        _db.Set<IdempotencyKey>().Add(new IdempotencyKey
        {
            OrgId = orgId,
            Scope = scope,
            Key = key,
            RequestHash = requestHash,
            ResponseRef = responseRef,
            CreatedAtUtc = _clock.UtcNow
        });
        return Task.CompletedTask;
    }
}
