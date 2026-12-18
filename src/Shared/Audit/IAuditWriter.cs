namespace Ims.Shared.Audit;

/// <summary>Explicitly appends an audit row inside the current transaction.</summary>
public interface IAuditWriter
{
    void Add(
        string entityType,
        string entityId,
        string action,
        object? before = null,
        object? after = null,
        Guid? orgId = null,
        Guid? branchId = null);
}
