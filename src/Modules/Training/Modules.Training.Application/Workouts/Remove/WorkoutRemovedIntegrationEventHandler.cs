using Application.Abstractions.Events;

namespace Modules.Training.Application.Workouts.Remove;

internal sealed class WorkoutRemovedIntegrationEventHandler : IIntegrationEventHandler<WorkoutRemovedIntegrationEvent>
{
    public async Task HandleAsync(WorkoutRemovedIntegrationEvent integrationEvent, CancellationToken cancellationToken = default)
    {
        await Task.Delay(1000, cancellationToken);
    }
}
