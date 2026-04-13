using Application.Abstractions.Caching;

namespace Modules.Training.Application.Workouts.GetById;

public sealed record GetWorkoutByIdQuery(Guid WorkoutId) : ICachedQuery<WorkoutResponse>
{
    public string CacheKey => WorkoutCacheKeys.ById(WorkoutId);

    public TimeSpan? Expiration => null;
}
