using Application.Abstractions.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Infrastructure.Events;

internal sealed class IntegrationEventDispatcher(IServiceProvider serviceProvider) : IIntegrationEventDispatcher
{
    public async Task DispatchAsync(IIntegrationEvent integrationEvent, CancellationToken cancellationToken = default)
    {
        Type handlerType = typeof(IIntegrationEventHandler<>).MakeGenericType(integrationEvent.GetType());
        IEnumerable<object> handlers = serviceProvider.GetServices(handlerType).OfType<object>();

        foreach (object handler in handlers)
        {
            await (Task)handlerType
                .GetMethod(nameof(IIntegrationEventHandler<IIntegrationEvent>.HandleAsync))!
                .Invoke(handler, [integrationEvent, cancellationToken])!;
        }
    }
}
