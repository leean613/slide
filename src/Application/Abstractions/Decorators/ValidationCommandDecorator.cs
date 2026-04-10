using Application.Abstractions.Messaging;
using FluentValidation;
using FluentValidation.Results;
using SharedKernel;

namespace Application.Abstractions.Decorators;

internal sealed class ValidationCommandDecorator<TCommand>(
    ICommandHandler<TCommand> inner,
    IEnumerable<IValidator<TCommand>> validators)
    : ICommandHandler<TCommand>
    where TCommand : ICommand
{
    public async Task<Result> HandleAsync(TCommand command, CancellationToken cancellationToken = default)
    {
        ValidationFailure[] failures = await ValidateAsync(command, cancellationToken);

        if (failures.Length > 0)
        {
            return Result.Failure(CreateValidationError(failures));
        }

        return await inner.HandleAsync(command, cancellationToken);
    }

    private async Task<ValidationFailure[]> ValidateAsync(TCommand command, CancellationToken ct)
    {
        if (!validators.Any())
        {
            return [];
        }

        var context = new ValidationContext<TCommand>(command);
        ValidationResult[] results = await Task.WhenAll(validators.Select(v => v.ValidateAsync(context, ct)));

        return results.Where(r => !r.IsValid).SelectMany(r => r.Errors).ToArray();
    }

    private static ValidationError CreateValidationError(ValidationFailure[] failures) =>
        new(failures.Select(f => Error.Problem(f.ErrorCode, f.ErrorMessage)).ToArray());
}

internal sealed class ValidationCommandDecorator<TCommand, TResponse>(
    ICommandHandler<TCommand, TResponse> inner,
    IEnumerable<IValidator<TCommand>> validators)
    : ICommandHandler<TCommand, TResponse>
    where TCommand : ICommand<TResponse>
{
    public async Task<Result<TResponse>> HandleAsync(TCommand command, CancellationToken cancellationToken = default)
    {
        ValidationFailure[] failures = await ValidateAsync(command, cancellationToken);

        if (failures.Length > 0)
        {
            return Result.Failure<TResponse>(CreateValidationError(failures));
        }

        return await inner.HandleAsync(command, cancellationToken);
    }

    private async Task<ValidationFailure[]> ValidateAsync(TCommand command, CancellationToken ct)
    {
        if (!validators.Any())
        {
            return [];
        }

        var context = new ValidationContext<TCommand>(command);
        ValidationResult[] results = await Task.WhenAll(validators.Select(v => v.ValidateAsync(context, ct)));

        return results.Where(r => !r.IsValid).SelectMany(r => r.Errors).ToArray();
    }

    private static ValidationError CreateValidationError(ValidationFailure[] failures) =>
        new(failures.Select(f => Error.Problem(f.ErrorCode, f.ErrorMessage)).ToArray());
}
