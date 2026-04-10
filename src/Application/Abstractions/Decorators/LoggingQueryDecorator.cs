using Application.Abstractions.Messaging;
using Microsoft.Extensions.Logging;
using Serilog.Context;
using SharedKernel;

namespace Application.Abstractions.Decorators;

internal sealed class LoggingQueryDecorator<TQuery, TResponse>(
    IQueryHandler<TQuery, TResponse> inner,
    ILogger<LoggingQueryDecorator<TQuery, TResponse>> logger)
    : IQueryHandler<TQuery, TResponse>
    where TQuery : IQuery<TResponse>
{
    public async Task<Result<TResponse>> HandleAsync(TQuery query, CancellationToken cancellationToken = default)
    {
        string queryName = typeof(TQuery).Name;

        logger.LogInformation("Processing query {QueryName}", queryName);

        Result<TResponse> result = await inner.HandleAsync(query, cancellationToken);

        if (result.IsSuccess)
        {
            logger.LogInformation("Completed query {QueryName}", queryName);
        }
        else
        {
            using (LogContext.PushProperty("Error", result.Error, true))
            {
                logger.LogError("Completed query {QueryName} with error", queryName);
            }
        }

        return result;
    }
}
