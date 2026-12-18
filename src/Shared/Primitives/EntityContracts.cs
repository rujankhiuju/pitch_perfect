using Ims.Shared.Events;

namespace Ims.Shared.Primitives;

/// <summary>Marker for every row that belongs to an organization and is protected by RLS.</summary>
public interface IHasOrgId
{
    Guid OrgId { get; set; }
}

/// <summary>Marker for rows owned by a branch. Branch scoping is enforced by handlers.</summary>
public interface IHasBranchId
{
    Guid BranchId { get; set; }
}

public interface IHasTimestamps
{
    DateTimeOffset CreatedAt { get; set; }
    DateTimeOffset UpdatedAt { get; set; }
}

public interface IHasDomainEvents
{
    IReadOnlyList<IDomainEvent> DomainEvents { get; }
    void RaiseDomainEvent(IDomainEvent domainEvent);
    void ClearDomainEvents();
}

public abstract class Entity
{
    public Guid Id { get; set; } = Guid.NewGuid();
}

public abstract class TenantEntity : Entity, IHasOrgId, IHasDomainEvents
{
    public Guid OrgId { get; set; }

    private readonly List<IDomainEvent> _domainEvents = new();

    public IReadOnlyList<IDomainEvent> DomainEvents => _domainEvents;

    public void RaiseDomainEvent(IDomainEvent domainEvent) => _domainEvents.Add(domainEvent);

    public void ClearDomainEvents() => _domainEvents.Clear();
}

public abstract class BranchEntity : TenantEntity, IHasBranchId
{
    public Guid BranchId { get; set; }
}

/// <summary>Soft-deletable master data (products, warehouses, etc.). Deletes become tombstones for sync.</summary>
public interface ISoftDeletable
{
    bool IsDeleted { get; set; }
    DateTimeOffset? DeletedAt { get; set; }
}
