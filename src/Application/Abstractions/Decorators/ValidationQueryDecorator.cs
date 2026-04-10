using Application.Abstractions.Messaging;
using FluentValidation;
using FluentValidation.Results;
using SharedKernel;

namespace Application.Abstractions.Decorators;

internal sealed class ValidationQueryDecorator<TQuery, TResponse>(
    IQueryHandler<TQuery, TResponse> inner,
    IEnumerable<IValidator<TQuery>> validators)
    : IQueryHandler<TQuery, TResponse>
    where TQuery : IQuery<TResponse>
{
    public async Task<Result<TResponse>> HandleAsync(TQuery query, CancellationToken cancellationToken = default)
    {
        ValidationFailure[] failures = await ValidateAsync(query, cancellationToken);

        if (failures.Length > 0)
        {
            return Result.Failure<TResponse>(CreateValidationError(failures));
        }

        return await inner.HandleAsync(query, cancellationToken);
    }

    private async Task<ValidationFailure[]> ValidateAsync(TQuery query, CancellationToken ct)
    {
        if (!validators.Any())
        {
            return [];
        }

        var context = new ValidationContext<TQuery>(query);
        ValidationResult[] results = await Task.WhenAll(validators.Select(v => v.ValidateAsync(context, ct)));

        return results.Where(r => !r.IsValid).SelectMany(r => r.Errors).ToArray();
    }

    private static ValidationError CreateValidationError(ValidationFailure[] failures) =>
        new(failures.Select(f => Error.Problem(f.ErrorCode, f.ErrorMessage)).ToArray());
}
