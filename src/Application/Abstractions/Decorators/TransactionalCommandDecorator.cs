using Application.Abstractions.Messaging;
using Microsoft.Extensions.Logging;
using SharedKernel;

namespace Application.Abstractions.Decorators;

internal sealed class TransactionalCommandDecorator<TCommand>(
    ICommandHandler<TCommand> inner,
    ILogger<TransactionalCommandDecorator<TCommand>> logger)
    : ICommandHandler<TCommand>
    where TCommand : ICommand
{
    public async Task<Result> HandleAsync(TCommand command, CancellationToken cancellationToken = default)
    {
        // Only activate for commands that explicitly require a transaction
        if (command is not ITransactionalCommand)
        {
            return await inner.HandleAsync(command, cancellationToken);
        }

        // TODO: Inject IUnitOfWork and wrap in real transaction
        logger.LogInformation("Beginning transaction for {CommandName}", typeof(TCommand).Name);

        Result response = await inner.HandleAsync(command, cancellationToken);

        logger.LogInformation("Committed transaction for {CommandName}", typeof(TCommand).Name);

        return response;
    }
}

internal sealed class TransactionalCommandDecorator<TCommand, TResponse>(
    ICommandHandler<TCommand, TResponse> inner,
    ILogger<TransactionalCommandDecorator<TCommand, TResponse>> logger)
    : ICommandHandler<TCommand, TResponse>
    where TCommand : ICommand<TResponse>
{
    public async Task<Result<TResponse>> HandleAsync(TCommand command, CancellationToken cancellationToken = default)
    {
        if (command is not ITransactionalCommand)
        {
            return await inner.HandleAsync(command, cancellationToken);
        }

        // TODO: Inject IUnitOfWork and wrap in real transaction
        logger.LogInformation("Beginning transaction for {CommandName}", typeof(TCommand).Name);

        Result<TResponse> response = await inner.HandleAsync(command, cancellationToken);

        logger.LogInformation("Committed transaction for {CommandName}", typeof(TCommand).Name);

        return response;
    }
}
