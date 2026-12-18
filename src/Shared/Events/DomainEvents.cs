namespace Ims.Shared.Events;

public interface IDomainEvent
{
    DateTimeOffset OccurredAtUtc { get; }
}

public interface IDomainEventHandler<in TEvent> where TEvent : IDomainEvent
{
    Task HandleAsync(TEvent domainEvent, CancellationToken cancellationToken = default);
}

/// <summary>
/// In-process synchronous dispatcher. Handlers run inside the caller's DbContext/transaction.
/// </summary>
public interface IDomainEventDispatcher
{
    Task DispatchAsync(IReadOnlyList<IDomainEvent> domainEvents, CancellationToken cancellationToken = default);
}
