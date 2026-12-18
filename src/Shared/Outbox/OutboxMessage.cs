namespace Ims.Shared.Outbox;

public static class OutboxStatuses
{
    public const string Pending = "pending";
    public const string Processing = "processing";
    public const string Delivered = "delivered";
    public const string DeadLetter = "dead_letter";
}

/// <summary>
/// Transactional outbox row. Written in the same transaction as the business change and
/// processed asynchronously by workers. Billing never waits for or depends on delivery.
/// </summary>
public sealed class OutboxMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrgId { get; set; }
    public Guid? BranchId { get; set; }
    public string MessageType { get; set; } = string.Empty;
    public Guid? AggregateId { get; set; }
    public string PayloadJson { get; set; } = "{}";
    public string RequestRedactedJson { get; set; } = "{}";
    public string Status { get; set; } = OutboxStatuses.Pending;
    public int AttemptCount { get; set; }
    public int MaxAttempts { get; set; } = 8;
    public DateTimeOffset NextAttemptAt { get; set; }
    public DateTimeOffset? LockedUntil { get; set; }
    public string? LockedBy { get; set; }
    public string? LastError { get; set; }
    public int? ResponseCode { get; set; }
    public string? ResponseRedactedJson { get; set; }
    public DateTimeOffset? SentAtUtc { get; set; }
    public DateTimeOffset? DeliveredAtUtc { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public interface IOutboxWriter
{
    Task EnqueueAsync(
        string messageType,
        Guid orgId,
        Guid? branchId,
        Guid? aggregateId,
        string payloadJson,
        CancellationToken cancellationToken = default);
}

public interface IOutboxDispatcher
{
    Task<int> ProcessBatchAsync(string workerId, int batchSize, CancellationToken cancellationToken = default);
}
