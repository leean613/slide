namespace Modules.Training.Application.Workouts;

/// <summary>
/// Centralised cache key definitions for the Training module — Workouts.
/// Use these constants in both ICachedQuery implementations and
/// command handlers that call ICacheService.RemoveAsync().
/// </summary>
public static class WorkoutCacheKeys
{
    public static string ById(Guid workoutId) => $"workout-by-id-{workoutId}";
}
