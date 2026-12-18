using System.Data;
using System.Data.Common;
using Ims.Api.Data;
using Ims.Api.Infrastructure;
using Ims.Shared.Outbox;
using Ims.Shared.Security;
using Ims.Shared.Time;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Ims.Api.Outbox;

public sealed class OutboxDispatcher : IOutboxDispatcher
{
    private readonly AppDbContext _db;
    private readonly ITenantContextSetter _tenantSetter;
    private readonly IClock _clock;
    private readonly ICbmsClient _cbmsClient;
    private readonly ILogger<OutboxDispatcher> _logger;
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(2);

    public OutboxDispatcher(
        AppDbContext db,
        ITenantContextSetter tenantSetter,
        IClock clock,
        ICbmsClient cbmsClient,
        ILogger<OutboxDispatcher> logger)
    {
        _db = db;
        _tenantSetter = tenantSetter;
        _clock = clock;
        _cbmsClient = cbmsClient;
        _logger = logger;
    }

    public async Task<int> ProcessBatchAsync(string workerId, int batchSize, CancellationToken cancellationToken = default)
    {
        if (batchSize <= 0) return 0;
        batchSize = Math.Min(batchSize, 100);
        var orgIds = await ListOrgIdsAsync(cancellationToken);
        var processed = 0;
        foreach (var orgId in orgIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var claimed = await ClaimAsync(orgId, workerId, batchSize, cancellationToken);
            foreach (var item in claimed)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await ProcessMessageAsync(item, cancellationToken);
                processed++;
            }
            _db.ChangeTracker.Clear();
        }
        return processed;
    }

    private async Task<IReadOnlyList<Guid>> ListOrgIdsAsync(CancellationToken cancellationToken)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose) await connection.OpenAsync(cancellationToken);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT org_id FROM shared.list_org_ids() ORDER BY org_id";
            var ids = new List<Guid>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken)) ids.Add(reader.GetGuid(0));
            return ids;
        }
        finally
        {
            if (shouldClose) await connection.CloseAsync();
        }
    }

    private async Task<List<ClaimedOutboxMessage>> ClaimAsync(Guid orgId, string workerId, int batchSize, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var leaseUntil = now.Add(LeaseDuration);
        _db.ChangeTracker.Clear();
        await using var tx = await _db.Database.BeginTransactionAsync(cancellationToken);
        await _tenantSetter.SetTenantAsync(orgId, null, cancellationToken);
        var connection = _db.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open) await connection.OpenAsync(cancellationToken);
        var claimed = new List<ClaimedOutboxMessage>();
        try
        {
            await using var command = connection.CreateCommand();
            command.Transaction = tx.GetDbTransaction();
            command.CommandText = """
                UPDATE shared.outbox_messages
                SET status = 'processing', locked_by = @worker, locked_until = @lease, updated_at = @now
                WHERE id IN (
                    SELECT id FROM shared.outbox_messages
                    WHERE org_id = @org
                      AND ((status = 'pending' AND next_attempt_at <= @now)
                        OR (status = 'processing' AND locked_until IS NOT NULL AND locked_until <= @now))
                    ORDER BY next_attempt_at, created_at
                    LIMIT @batch
                    FOR UPDATE SKIP LOCKED
                )
                RETURNING id, org_id, message_type, aggregate_id, payload_json, attempt_count, max_attempts
                """;
            AddParameter(command, "worker", workerId);
            AddParameter(command, "lease", leaseUntil);
            AddParameter(command, "now", now);
            AddParameter(command, "org", orgId);
            AddParameter(command, "batch", batchSize);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                claimed.Add(new ClaimedOutboxMessage(
                    reader.GetGuid(0),
                    reader.GetGuid(1),
                    reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetGuid(3),
                    reader.GetString(4),
                    reader.GetInt32(5),
                    reader.GetInt32(6)));
            }
        }
        finally
        {
            await tx.CommitAsync(cancellationToken);
        }
        return claimed;
    }

    private async Task ProcessMessageAsync(ClaimedOutboxMessage claimed, CancellationToken cancellationToken)
    {
        await using var tx = await _db.Database.BeginTransactionAsync(cancellationToken);
        await _tenantSetter.SetTenantAsync(claimed.OrgId, null, cancellationToken);
        var message = await _db.Set<OutboxMessage>().SingleOrDefaultAsync(m => m.Id == claimed.Id, cancellationToken);
        if (message is null) { await tx.CommitAsync(cancellationToken); return; }

        var now = _clock.UtcNow;
        message.AttemptCount = claimed.AttemptCount + 1;
        message.RequestRedactedJson = AuditSerialization.RedactJson(claimed.PayloadJson);
        message.SentAtUtc = now;
        try
        {
            var result = await _cbmsClient.SendAsync(message, cancellationToken);
            message.ResponseCode = result.StatusCode;
            message.ResponseRedactedJson = result.RedactedResponseJson;
            if (result.Delivered)
            {
                message.Status = OutboxStatuses.Delivered;
                message.DeliveredAtUtc = now;
                message.LastError = null;
                message.LockedUntil = null;
                message.LockedBy = null;
            }
            else
            {
                ApplyFailure(message, $"CBMS responded with HTTP {result.StatusCode}.", now);
            }
        }
        catch (Exception ex)
        {
            var safeError = ex.Message.Length > 1000 ? ex.Message[..1000] : ex.Message;
            ApplyFailure(message, safeError, now);
        }
        message.UpdatedAt = now;
        await _db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        _db.ChangeTracker.Clear();
    }

    private static void ApplyFailure(OutboxMessage message, string error, DateTimeOffset now)
    {
        message.LastError = error;
        message.LockedUntil = null;
        message.LockedBy = null;
        if (message.AttemptCount >= message.MaxAttempts)
        {
            message.Status = OutboxStatuses.DeadLetter;
            return;
        }
        message.Status = OutboxStatuses.Pending;
        var exponent = Math.Min(message.AttemptCount - 1, 10);
        var baseSeconds = Math.Min(3600, 30 * Math.Pow(2, exponent));
        var jitter = 0.8 + Random.Shared.NextDouble() * 0.4;
        message.NextAttemptAt = now.AddSeconds(baseSeconds * jitter);
    }

    private static void AddParameter(DbCommand command, string name, object value)
    {
        var p = command.CreateParameter();
        p.ParameterName = name;
        p.Value = value;
        command.Parameters.Add(p);
    }

    private sealed record ClaimedOutboxMessage(
        Guid Id,
        Guid OrgId,
        string MessageType,
        Guid? AggregateId,
        string PayloadJson,
        int AttemptCount,
        int MaxAttempts);
}
