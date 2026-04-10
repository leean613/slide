using Application.Abstractions.Messaging;
using Microsoft.Extensions.Logging;
using Serilog.Context;
using SharedKernel;

namespace Application.Abstractions.Decorators;

internal sealed class LoggingCommandDecorator<TCommand>(
    ICommandHandler<TCommand> inner,
    ILogger<LoggingCommandDecorator<TCommand>> logger)
    : ICommandHandler<TCommand>
    where TCommand : ICommand
{
    public async Task<Result> HandleAsync(TCommand command, CancellationToken cancellationToken = default)
    {
        string commandName = typeof(TCommand).Name;

        logger.LogInformation("Processing command {CommandName}", commandName);

        Result result = await inner.HandleAsync(command, cancellationToken);

        if (result.IsSuccess)
        {
            logger.LogInformation("Completed command {CommandName}", commandName);
        }
        else
        {
            using (LogContext.PushProperty("Error", result.Error, true))
            {
                logger.LogError("Completed command {CommandName} with error", commandName);
            }
        }

        return result;
    }
}

internal sealed class LoggingCommandDecorator<TCommand, TResponse>(
    ICommandHandler<TCommand, TResponse> inner,
    ILogger<LoggingCommandDecorator<TCommand, TResponse>> logger)
    : ICommandHandler<TCommand, TResponse>
    where TCommand : ICommand<TResponse>
{
    public async Task<Result<TResponse>> HandleAsync(TCommand command, CancellationToken cancellationToken = default)
    {
        string commandName = typeof(TCommand).Name;

        logger.LogInformation("Processing command {CommandName}", commandName);

        Result<TResponse> result = await inner.HandleAsync(command, cancellationToken);

        if (result.IsSuccess)
        {
            logger.LogInformation("Completed command {CommandName}", commandName);
        }
        else
        {
            using (LogContext.PushProperty("Error", result.Error, true))
            {
                logger.LogError("Completed command {CommandName} with error", commandName);
            }
        }

        return result;
    }
}
