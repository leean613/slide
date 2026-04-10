using Application.Abstractions.Messaging;
using Modules.Training.Application.Workouts.GetById;
using SharedKernel;
using Web.Api.Extensions;
using Web.Api.Infrastructure;

namespace Web.Api.Endpoints.Workouts;

public sealed class Get : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("workouts/{workoutId}", async (
            Guid workoutId,
            IDispatcher dispatcher,
            CancellationToken cancellationToken) =>
        {
            var query = new GetWorkoutByIdQuery(workoutId);

            Result<WorkoutResponse> result = await dispatcher.QueryAsync<GetWorkoutByIdQuery, WorkoutResponse>(query, cancellationToken);

            return result.Match(Results.Ok, CustomResults.Problem);
        })
        .WithTags(Tags.Workouts);
    }
}
