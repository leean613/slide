# How Caching Works

This document explains the **opt-in distributed caching** system used in RunTrackr.
The implementation follows the **Decorator Pattern** — caching is transparent to the handler and is activated simply by implementing an interface on the query.

> **Example used throughout:** `GET /users/{userId}` → `GetUserByIdQuery`

---

## Overview

```
HTTP Request
    │
    ▼
Dispatcher.QueryAsync()
    │
    ▼
LoggingQueryDecorator        ← outermost
    │
    ▼
ValidationQueryDecorator
    │
    ▼
CachingQueryDecorator        ← checks Redis before calling real handler
    │
    ▼
GetUserByIdQueryHandler      ← hits the database only on a cache miss
```

The decorator chain is wired once in `Application/DependencyInjection.cs` using Scrutor's `Decorate()` and applies to **every** query handler automatically.

---

## Step 1 — The Controller Dispatches a Query

The controller sends a query object through `IDispatcher` — it never touches a repository directly.

```csharp
app.MapGet("/users/{userId}", async (Guid userId, IDispatcher dispatcher, CancellationToken ct) =>
{
    var query = new GetUserByIdQuery(userId);

    Result<UserResponse> result = await dispatcher.QueryAsync<GetUserByIdQuery, UserResponse>(query, ct);

    return result.IsSuccess ? Results.Ok(result.Value) : Results.NotFound();
});
```

`IDispatcher.QueryAsync` resolves the `IQueryHandler<TQuery, TResponse>` from DI.
Because Scrutor has wrapped it, what it resolves is the **outermost decorator**, not the real handler.

```csharp
// Application/Abstractions/Messaging/IDispatcher.cs
Task<Result<TResponse>> QueryAsync<TQuery, TResponse>(TQuery query, CancellationToken cancellationToken = default)
    where TQuery : IQuery<TResponse>;
```

---

## Step 2 — The Decorator Chain

Scrutor's `Decorate()` wraps every `IQueryHandler<,>` at startup time.
The last call to `Decorate()` becomes the outermost wrapper:

```csharp
// Application/DependencyInjection.cs
services.Decorate(typeof(IQueryHandler<,>), typeof(CachingQueryDecorator<,>));    // inner-most wrapper
services.Decorate(typeof(IQueryHandler<,>), typeof(ValidationQueryDecorator<,>));
services.Decorate(typeof(IQueryHandler<,>), typeof(LoggingQueryDecorator<,>));    // outer-most wrapper
```

Resulting call stack at runtime:

```
Dispatcher
  └─► LoggingQueryDecorator.HandleAsync()
          └─► ValidationQueryDecorator.HandleAsync()
                  └─► CachingQueryDecorator.HandleAsync()   ← cache gate runs here
                              └─► GetUserByIdQueryHandler.HandleAsync()   ← DB query
```

---

## Step 3 — Opt a Query Into Caching via `ICachedQuery`

A query opts into caching by implementing `ICachedQuery<TResponse>` instead of plain `IQuery<TResponse>`.

```csharp
// Application/Abstractions/Caching/ICachedQuery.cs
public interface ICachedQuery<TResponse> : IQuery<TResponse>, ICachedQuery;

public interface ICachedQuery
{
    string CacheKey { get; }       // unique key used in Redis
    TimeSpan? Expiration { get; }  // null = use the 2-minute default
}
```

Example — `GetUserByIdQuery` opts in:

```csharp
// Modules.Users.Application/Users/GetById/GetUserByIdQuery.cs
public sealed record GetUserByIdQuery(Guid UserId) : ICachedQuery<UserResponse>
{
    // Each user gets a unique Redis key, e.g. "user-by-id-3fa85f64-..."
    public string CacheKey => $"user-by-id-{UserId}";

    // null → use the default 2-minute expiration
    public TimeSpan? Expiration => null;
}
```

> **Any query that does NOT implement `ICachedQuery` is silently passed through** by the decorator without touching Redis.

---

## Step 4 — `CachingQueryDecorator` Runs the Cache Gate

```csharp
// Application/Abstractions/Decorators/CachingQueryDecorator.cs
public async Task<Result<TResponse>> HandleAsync(TQuery query, CancellationToken cancellationToken = default)
{
    // Gate 1 — Does this query opt into caching?
    if (query is not ICachedQuery cachedQuery)
    {
        return await inner.HandleAsync(query, cancellationToken);  // pass through
    }

    string queryName = typeof(TQuery).Name;  // e.g. "GetUserByIdQuery"

    // Gate 2 — Is the result already in Redis?
    Result<UserResponse>? cached = await cacheService.GetAsync<Result<UserResponse>>(
        cachedQuery.CacheKey,
        cancellationToken);

    if (cached is not null)
    {
        logger.LogInformation("Cache hit for {QueryName}", queryName);
        return cached;  // ✅ Return immediately — no DB call
    }

    // Gate 3 — Cache miss: call the real handler
    logger.LogInformation("Cache miss for {QueryName}", queryName);

    Result<UserResponse> result = await inner.HandleAsync(query, cancellationToken);

    // Gate 4 — Only store successful results in Redis
    if (result.IsSuccess)
    {
        await cacheService.SetAsync(
            cachedQuery.CacheKey,
            result,
            cachedQuery.Expiration,   // null → 2-minute default
            cancellationToken);
    }

    return result;
}
```

Decision flowchart:

```
incoming query
    │
    ├─ implements ICachedQuery? ──No──► inner.HandleAsync()  [no Redis]
    │
    Yes
    │
    ├─ CacheService.GetAsync("user-by-id-{guid}")
    │       │
    │   hit ──► return cached  [no DB call]
    │       │
    │    miss
    │       │
    │       ▼
    │   inner.HandleAsync()  [DB query]
    │       │
    │   result.IsSuccess?
    │       Yes → CacheService.SetAsync(key, result, TTL)
    │       No  → return error as-is  [errors are never cached]
```

---

## Step 5 — `CacheService` Serializes and Talks to Redis

`CacheService` wraps ASP.NET Core's `IDistributedCache` and handles JSON serialization using `System.Text.Json`.
`ArrayBufferWriter<byte>` is used to avoid intermediate allocations.

```csharp
// Infrastructure/Caching/CacheService.cs
internal sealed class CacheService(IDistributedCache cache) : ICacheService
{
    public async Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default)
    {
        byte[]? bytes = await cache.GetAsync(key, cancellationToken);  // Redis GET
        return bytes is null ? default : JsonSerializer.Deserialize<T>(bytes);
    }

    public Task SetAsync<T>(string key, T value, TimeSpan? expiration = null, CancellationToken cancellationToken = default)
    {
        byte[] bytes = Serialize(value);
        return cache.SetAsync(key, bytes, CacheOptions.Create(expiration), cancellationToken);  // Redis SET EX
    }

    public Task RemoveAsync(string key, CancellationToken cancellationToken = default) =>
        cache.RemoveAsync(key, cancellationToken);  // Redis DEL

    private static byte[] Serialize<T>(T value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer);
        JsonSerializer.Serialize(writer, value);
        return buffer.WrittenSpan.ToArray();
    }
}
```

The `ICacheService` abstraction lives in the **Application** layer so query decorators can reference it without depending on Infrastructure:

```csharp
// Application/Abstractions/Caching/ICacheService.cs
public interface ICacheService
{
    Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default);
    Task SetAsync<T>(string key, T value, TimeSpan? expiration = null, CancellationToken cancellationToken = default);
    Task RemoveAsync(string key, CancellationToken cancellationToken = default);
}
```

---

## Step 6 — TTL is Resolved by `CacheOptions`

```csharp
// Infrastructure/Caching/CacheOptions.cs
public static class CacheOptions
{
    // Default: 2 minutes absolute expiration
    public static DistributedCacheEntryOptions DefaultExpiration => new()
    {
        AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2)
    };

    // If the query specifies a custom TTL, use it; otherwise fall back to the default
    public static DistributedCacheEntryOptions Create(TimeSpan? expiration) =>
        expiration is not null
            ? new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = expiration }
            : DefaultExpiration;
}
```

`GetUserByIdQuery.Expiration` returns `null`, so the entry lives for **2 minutes**.

---

## Complete End-to-End Trace

```
① HTTP GET /users/abc-123

② Dispatcher.QueryAsync<GetUserByIdQuery, UserResponse>()

③ LoggingQueryDecorator     → logs "Handling GetUserByIdQuery"

④ ValidationQueryDecorator  → no validators defined → passes through

⑤ CachingQueryDecorator
    ├─ query is ICachedQuery? YES
    ├─ CacheService.GetAsync("user-by-id-abc-123")
    │       └─ Redis GET "user-by-id-abc-123"
    │
    ├─ [FIRST REQUEST]  Cache miss
    │       └─ inner.HandleAsync() → SQL → UserResponse
    │       └─ result.IsSuccess = true
    │       └─ CacheService.SetAsync("user-by-id-abc-123", result, TTL=2min)
    │               └─ JSON serialize → Redis SET EX 120
    │
    └─ [SUBSEQUENT REQUESTS within 2 min]  Cache hit
            └─ JSON deserialize → return immediately  (no SQL)

⑥ Result<UserResponse> propagates back up the chain

⑦ HTTP 200 OK { id, name, email, ... }
```

---

## How to Add Caching to a New Query

1. Change `IQuery<TResponse>` to `ICachedQuery<TResponse>` in the query record.
2. Implement `CacheKey` with a unique, deterministic string that includes any query parameters.
3. Implement `Expiration` — return `null` for the 2-minute default, or a custom `TimeSpan`.

```csharp
// Before — no caching
public sealed record GetActivityByIdQuery(Guid ActivityId) : IQuery<ActivityResponse>;

// After — cached for 5 minutes
public sealed record GetActivityByIdQuery(Guid ActivityId) : ICachedQuery<ActivityResponse>
{
    public string CacheKey    => $"activity-by-id-{ActivityId}";
    public TimeSpan? Expiration => TimeSpan.FromMinutes(5);
}
```

No changes are needed to the handler, validator, or any decorator — the `CachingQueryDecorator` detects `ICachedQuery` automatically at runtime.

---

## Cache Invalidation

The cache is **TTL-based by default** — entries expire automatically after 2 minutes.
For mutations that must take immediate effect, explicitly delete the key after writing to the database.

### Step 1 — Centralise the cache key

Define a static helper so the query and any future invalidating command share the **exact same string**:

```csharp
// Modules.Users.Application/Users/UserCacheKeys.cs
public static class UserCacheKeys
{
    public static string ById(Guid userId) => $"user-by-id-{userId}";
}
```

Reference it in the query instead of an inline literal:

```csharp
// GetUserByIdQuery.cs
public string CacheKey => UserCacheKeys.ById(UserId);  // ← was $"user-by-id-{UserId}"
```

### Step 2 — Call `RemoveAsync` in the command handler

Inject `ICacheService` and call `RemoveAsync` **after** `SaveChangesAsync`:

```csharp
// Example: UpdateUserCommandHandler.cs
internal sealed class UpdateUserCommandHandler(
    IUserRepository userRepository,
    IUnitOfWork unitOfWork,
    ICacheService cacheService) : ICommandHandler<UpdateUserCommand>
{
    public async Task<Result> HandleAsync(UpdateUserCommand command, CancellationToken cancellationToken)
    {
        User? user = await userRepository.GetByIdAsync(command.UserId, cancellationToken);
        if (user is null)
            return Result.Failure(UserErrors.NotFound(command.UserId));

        user.Update(command.Name);

        await unitOfWork.SaveChangesAsync(cancellationToken);

        // Invalidate the stale cached query result
        await cacheService.RemoveAsync(UserCacheKeys.ById(command.UserId), cancellationToken);

        return Result.Success();
    }
}
```

### When to invalidate

| Operation | Cache action |
|-----------|-------------|
| `POST` — create new entity | None (no existing entry to remove) |
| `PUT` / `PATCH` — update entity | `RemoveAsync(key)` after `SaveChangesAsync` |
| `DELETE` — delete entity | `RemoveAsync(key)` after `SaveChangesAsync` |
| Read-only query | Handled automatically by `CachingQueryDecorator` |

> **Rule:** only invalidate in commands that mutate the **same data** a cached query reads.
> A command that touches an unrelated aggregate does not need to touch the cache.

---
## Current Status: Caching is DISABLED at Runtime

The `AddCaching()` call is commented out in `Infrastructure/DependencyInjection.cs`:

```csharp
public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
{
    // ...
    //AddCaching(services, configuration);   ← not registered
    // ...
}

// private static void AddCaching(IServiceCollection services, IConfiguration configuration)
// {
//     services.AddDistributedMemoryCache();
//     services.AddSingleton<ICacheService, CacheService>();
// }
```

> ⚠️ `CachingQueryDecorator` **is** registered (via `services.Decorate(...)`), but because `ICacheService` is not in the DI container, the app will throw `InvalidOperationException` if any `ICachedQuery` is executed.

### To enable caching

**Option A — In-memory (development / no Redis required):**

```csharp
private static void AddCaching(IServiceCollection services)
{
    services.AddDistributedMemoryCache();
    services.AddSingleton<ICacheService, CacheService>();
}
```

**Option B — Redis (production):**

```csharp
private static void AddCaching(IServiceCollection services, IConfiguration configuration)
{
    services.AddStackExchangeRedisCache(options =>
        options.Configuration = configuration.GetConnectionString("Cache"));

    services.AddSingleton<ICacheService, CacheService>();
}
```

Add the Redis connection string to `appsettings.json`:


## How to Enable Caching in This Project

Everything is already wired — NuGet package installed, connection string configured, Redis in Docker.
Enabling caching is a **3-line change**.

---

### Step 1 — Verify Redis is running

Redis is already defined in `docker-compose.yml` as `runtrackr-redis`:

```yaml
# docker-compose.yml
runtrackr-redis:
  image: redis:7
  container_name: runtrackr.redis
  restart: always
  ports:
    - '6379:6379'
```

Start it from the solution root (runs all services including Redis):

```powershell
docker compose up -d runtrackr-redis
```

To verify it is up:

```powershell
docker ps --filter name=runtrackr.redis
```

---

### Step 2 — Verify the connection string

`appsettings.Development.json` already has the Redis connection string:

```json
{
  "ConnectionStrings": {
    "Database":    "Host=localhost;Port=5432;...",
    "Cache":       "localhost:6379",
    "BlobStorage": "UseDevelopmentStorage=true;"
  }
}
```

No changes needed here for local development.

---

### Step 3 — Uncomment `AddCaching` in `Infrastructure/DependencyInjection.cs`

Open `src/Infrastructure/DependencyInjection.cs` and apply this diff:

```diff
 public static IServiceCollection AddInfrastructure(
     this IServiceCollection services,
     IConfiguration configuration)
 {
     services.AddSingleton<IDateTimeProvider, DateTimeProvider>();
     services.AddTransient<INotificationService, NotificationService>();

     AddDatabase(services, configuration);
-    //AddCaching(services, configuration);
+    AddCaching(services, configuration);
     AddHealthChecks(services, configuration);
     AddMessaging(services);
     AddStorage(services, configuration);
     AddBackgroundJobs(services, configuration);

     return services;
 }
```

Then uncomment the method itself:

```diff
-// private static void AddCaching(IServiceCollection services, IConfiguration configuration)
-// {
-//     services.AddDistributedMemoryCache();
-//     services.AddSingleton<ICacheService, CacheService>();
-// }
+private static void AddCaching(IServiceCollection services, IConfiguration configuration)
+{
+    services.AddStackExchangeRedisCache(options =>
+        options.Configuration = configuration.GetConnectionString("Cache"));
+
+    services.AddSingleton<ICacheService, CacheService>();
+}
```

> `Microsoft.Extensions.Caching.StackExchangeRedis` is **already referenced** in `Infrastructure.csproj` — no NuGet install needed.

---

### Step 4 — Run the app and verify

Start the app:

```powershell
dotnet run --project src/Web.Api
```

Make two identical GET requests to a cached endpoint (e.g. `GET /users/{userId}`).
Check the logs — you should see:

```
[Information] Cache miss for GetUserByIdQuery    ← first request: DB hit + stored in Redis
[Information] Cache hit for GetUserByIdQuery     ← second request: served from Redis, no SQL
```

To inspect Redis directly:

```powershell
docker exec -it runtrackr.redis redis-cli
> KEYS *                          # list all cache keys
> GET "user-by-id-{your-guid}"   # inspect a specific entry
> TTL "user-by-id-{your-guid}"   # check seconds remaining
```

---

### ⚠️ Current Status: Caching is DISABLED at Runtime

The `AddCaching()` call is commented out. Because `ICacheService` is not registered in DI, the app will throw an `InvalidOperationException` at startup if any `ICachedQuery` is dispatched.

Follow the 3 steps above to enable it. No other code changes are required — the decorator chain, cache keys, and Redis container are all already in place.

---

## Tests Already Use Redis

Integration and functional tests spin up a real Redis instance using **Testcontainers** — no local Redis needed to run tests:

```csharp
// tests/Application.IntegrationTests/Abstractions/IntegrationTestWebAppFactory.cs
builder.UseSetting("ConnectionStrings:Cache", _redisContainer.GetConnectionString());
```

This means caching behaviour is fully tested. Enabling caching in production is a **configuration-only change** (Step 3 above).

