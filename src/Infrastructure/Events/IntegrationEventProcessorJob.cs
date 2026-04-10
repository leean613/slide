using Application.Abstractions.Events;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Events;

internal sealed class IntegrationEventProcessorJob(
    InMemoryMessageQueue queue,
    IIntegrationEventDispatcher dispatcher,
    ILogger<IntegrationEventProcessorJob> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (IIntegrationEvent integrationEvent in queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await dispatcher.DispatchAsync(integrationEvent, stoppingToken);
            }
            catch (Exception e)
            {
                logger.LogError(e, "Something went wrong! {IntegrationEventId}", integrationEvent.Id);
            }
        }
    }
}
