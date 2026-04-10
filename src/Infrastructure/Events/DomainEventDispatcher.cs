using Application.Abstractions.Events;
using Microsoft.Extensions.DependencyInjection;
using SharedKernel;

namespace Infrastructure.Events;

internal sealed class DomainEventDispatcher(IServiceProvider serviceProvider) : IDomainEventDispatcher
{
    public async Task DispatchAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
    {
        // Resolve IEnumerable<IDomainEventHandler<TConcreteEvent>> using the runtime type
        Type handlerType = typeof(IDomainEventHandler<>).MakeGenericType(domainEvent.GetType());
        IEnumerable<object> handlers = serviceProvider.GetServices(handlerType).OfType<object>();

        foreach (object handler in handlers)
        {
            // Call HandleAsync(domainEvent, ct) via reflection — same approach MediatR used internally
            await (Task)handlerType
                .GetMethod(nameof(IDomainEventHandler<IDomainEvent>.HandleAsync))!
                .Invoke(handler, [domainEvent, cancellationToken])!;
        }
    }
}
