namespace Ims.Shared.Audit;

/// <summary>Append-only audit row. Protected by UPDATE/DELETE trigger and RLS.</summary>
public sealed class AuditLog
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrgId { get; set; }
    public Guid? BranchId { get; set; }
    public Guid? UserId { get; set; }
    public string Actor { get; set; } = "system";
    public Guid? DeviceId { get; set; }
    public string? IpAddress { get; set; }
    public string EntityType { get; set; } = string.Empty;
    public string EntityId { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string? BeforeJson { get; set; }
    public string? AfterJson { get; set; }
    public DateTimeOffset OccurredAtUtc { get; set; }
}
