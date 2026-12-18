using System.Text.Json;
using Ims.Shared.Audit;
using Ims.Shared.Errors;
using Ims.Shared.Security;
using Ims.Shared.Time;
using Microsoft.EntityFrameworkCore;

namespace Ims.Api.Infrastructure;

public sealed class AuditWriter : IAuditWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly DbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;

    public AuditWriter(DbContext db, ICurrentUser currentUser, IClock clock)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
    }

    public void Add(
        string entityType,
        string entityId,
        string action,
        object? before = null,
        object? after = null,
        Guid? orgId = null,
        Guid? branchId = null)
    {
        var effectiveOrgId = orgId ?? _currentUser.OrgId
            ?? throw new DomainException(ErrorCodes.Unauthenticated, "Authentication is required to write audit records.", 401);
        var beforeJson = before is null ? null : AuditSerialization.RedactJson(JsonSerializer.Serialize(before, JsonOptions));
        var afterJson = after is null ? null : AuditSerialization.RedactJson(JsonSerializer.Serialize(after, JsonOptions));
        _db.Set<AuditLog>().Add(new AuditLog
        {
            OrgId = effectiveOrgId,
            BranchId = branchId ?? _currentUser.BranchId,
            UserId = _currentUser.UserId,
            Actor = _currentUser.Email ?? _currentUser.FullName ?? "system",
            DeviceId = _currentUser.DeviceId,
            IpAddress = _currentUser.IpAddress,
            EntityType = entityType.Length > 200 ? entityType[..200] : entityType,
            EntityId = entityId.Length > 100 ? entityId[..100] : entityId,
            Action = action.Length > 100 ? action[..100] : action,
            BeforeJson = beforeJson,
            AfterJson = afterJson,
            OccurredAtUtc = _clock.UtcNow
        });
    }
}
