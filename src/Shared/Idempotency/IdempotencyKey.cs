namespace Ims.Shared.Idempotency;

public sealed class IdempotencyKey
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrgId { get; set; }
    public string Scope { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
    public string RequestHash { get; set; } = string.Empty;
    public string ResponseRef { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
}

public enum IdempotencyOutcome
{
    Proceed,
    Replay,
    Conflict
}

public sealed record IdempotencyCheck(IdempotencyOutcome Outcome, string? ResponseRef);

/// <summary>
/// Idempotency guard backed by shared.idempotency_keys(org_id, scope, key) unique index.
/// Must be called inside the caller's transaction; serialization uses a transaction-scoped advisory lock.
/// </summary>
public interface IIdempotencyService
{
    Task<IdempotencyCheck> BeginAsync(Guid orgId, string scope, string key, string requestHash, CancellationToken cancellationToken = default);
    Task RecordAsync(Guid orgId, string scope, string key, string requestHash, string responseRef, CancellationToken cancellationToken = default);
}
