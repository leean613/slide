using Application.Abstractions.Caching;
using Application.Abstractions.Messaging;
using Microsoft.Extensions.Logging;
using SharedKernel;

namespace Application.Abstractions.Decorators;

internal sealed class CachingQueryDecorator<TQuery, TResponse>(
    IQueryHandler<TQuery, TResponse> inner,
    ICacheService cacheService,
    ILogger<CachingQueryDecorator<TQuery, TResponse>> logger)
    : IQueryHandler<TQuery, TResponse>
    where TQuery : IQuery<TResponse>
{
    public async Task<Result<TResponse>> HandleAsync(TQuery query, CancellationToken cancellationToken = default)
    {
        // Only activate for queries that opt into caching via ICachedQuery
        if (query is not ICachedQuery cachedQuery)
        {
            return await inner.HandleAsync(query, cancellationToken);
        }

        string queryName = typeof(TQuery).Name;

        Result<TResponse>? cached = await cacheService.GetAsync<Result<TResponse>>(
            cachedQuery.CacheKey, cancellationToken);

        if (cached is not null)
        {
            logger.LogInformation("Cache hit for {QueryName}", queryName);
            return cached;
        }

        logger.LogInformation("Cache miss for {QueryName}", queryName);

        Result<TResponse> result = await inner.HandleAsync(query, cancellationToken);

        if (result.IsSuccess)
        {
            await cacheService.SetAsync(
                cachedQuery.CacheKey,
                result,
                cachedQuery.Expiration,
                cancellationToken);
        }

        return result;
    }
}
