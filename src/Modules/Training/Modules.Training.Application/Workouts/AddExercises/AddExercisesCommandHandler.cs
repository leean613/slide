using Application.Abstractions.Caching;
using Application.Abstractions.Messaging;
using Modules.Training.Application.Abstractions.Data;
using Modules.Training.Domain.Workouts;
using SharedKernel;

namespace Modules.Training.Application.Workouts.AddExercises;

internal sealed class AddExercisesCommandHandler(
    IWorkoutRepository workoutRepository,
    IExerciseRepository exerciseRepository,
    IUnitOfWork unitOfWork,
    ICacheService cacheService)
    : ICommandHandler<AddExercisesCommand>
{
    public async Task<Result> HandleAsync(
        AddExercisesCommand request,
        CancellationToken cancellationToken)
    {
        Workout? workout = await workoutRepository.GetByIdAsync(
            request.WorkoutId,
            cancellationToken);

        if (workout is null)
        {
            return Result.Failure(WorkoutErrors.NotFound(request.WorkoutId));
        }

        var results = request
            .Exercises
            .Select(exercise => workout.AddExercise(
                exercise.ExerciseType,
                exercise.TargetType,
                exercise.DistanceInMeters,
                exercise.DurationInSeconds))
            .ToList();

        if (results.Any(r => r.IsFailure))
        {
            return Result.Failure(ValidationError.FromResults(results));
        }

        foreach (Exercise exercise in workout.Exercises)
        {
            exerciseRepository.Insert(exercise);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);

        await cacheService.RemoveAsync(WorkoutCacheKeys.ById(request.WorkoutId), cancellationToken);

        return Result.Success();
    }
}

