using Ims.Shared.Outbox;
using Ims.Shared.Time;
using Microsoft.EntityFrameworkCore;

namespace Ims.Api.Infrastructure;

public sealed class OutboxWriter : IOutboxWriter
{
    private readonly DbContext _db;
    private readonly IClock _clock;

    public OutboxWriter(DbContext db, IClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public Task EnqueueAsync(
        string messageType,
        Guid orgId,
        Guid? branchId,
        Guid? aggregateId,
        string payloadJson,
        CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;
        _db.Set<OutboxMessage>().Add(new OutboxMessage
        {
            OrgId = orgId,
            BranchId = branchId,
            MessageType = messageType,
            AggregateId = aggregateId,
            PayloadJson = string.IsNullOrWhiteSpace(payloadJson) ? "{}" : payloadJson,
            RequestRedactedJson = AuditSerialization.RedactJson(payloadJson),
            Status = OutboxStatuses.Pending,
            AttemptCount = 0,
            MaxAttempts = 8,
            NextAttemptAt = now,
            CreatedAt = now,
            UpdatedAt = now
        });
        return Task.CompletedTask;
    }
}
