using System.Reflection;
using System.Runtime.ExceptionServices;
using Ims.Shared.Events;

namespace Ims.Api.Infrastructure;

public sealed class DomainEventDispatcher : IDomainEventDispatcher
{
    private readonly IServiceProvider _services;

    public DomainEventDispatcher(IServiceProvider services) => _services = services;

    public async Task DispatchAsync(IReadOnlyList<IDomainEvent> domainEvents, CancellationToken cancellationToken = default)
    {
        foreach (var domainEvent in domainEvents)
        {
            var handlerType = typeof(IDomainEventHandler<>).MakeGenericType(domainEvent.GetType());
            var method = handlerType.GetMethod("HandleAsync")
                         ?? throw new InvalidOperationException($"Handler interface {handlerType.Name} has no HandleAsync method.");
            var handlers = _services.GetServices(handlerType);
            foreach (var handler in handlers)
            {
                if (handler is null) continue;
                try
                {
                    var task = (Task?)method.Invoke(handler, new object?[] { domainEvent, cancellationToken })
                               ?? throw new InvalidOperationException("Domain event handler returned null.");
                    await task;
                }
                catch (TargetInvocationException ex) when (ex.InnerException is not null)
                {
                    ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                    throw;
                }
            }
        }
    }
}
