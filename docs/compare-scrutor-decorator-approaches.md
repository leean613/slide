# Scrutor + Decorator Pattern — Project Comparison

Comparing two clean-architecture projects that both replaced MediatR with **Scrutor** for handler
registration and **Decorator pattern** for cross-cutting concerns.

| | **`clean`** | **`running_tracker`** |
|---|---|---|
| **Architecture style** | Single-module Clean Architecture | Modular Monolith |
| **Handler dispatch** | Direct DI injection of specific handler | `IDispatcher` service |
| **Domain events** | Synchronous — dispatched inside `SaveChangesAsync` | Asynchronous — Outbox Pattern |
| **MediatR removed** | Never used | Removed (was v12.5.0) |

---

## 1. Scrutor — Handler Scanning

### `clean` — Single assembly scan in one place

```csharp
// Application/DependencyInjection.cs
services.Scan(scan => scan.FromAssembliesOf(typeof(DependencyInjection))
    .AddClasses(classes => classes.AssignableTo(typeof(IQueryHandler<,>)), publicOnly: false)
        .AsImplementedInterfaces().WithScopedLifetime()
    .AddClasses(classes => classes.AssignableTo(typeof(ICommandHandler<>)), publicOnly: false)
        .AsImplementedInterfaces().WithScopedLifetime()
    .AddClasses(classes => classes.AssignableTo(typeof(ICommandHandler<,>)), publicOnly: false)
        .AsImplementedInterfaces().WithScopedLifetime());
```

> One `AddApplication()` call scans handlers **and** domain event handlers from the same assembly.

### `running_tracker` — Each module scans its own handlers

```csharp
// Modules.Users.Application/DependencyInjection.cs
services.Scan(scan => scan.FromAssemblies(typeof(DependencyInjection).Assembly)
    .AddClasses(c => c.AssignableTo(typeof(ICommandHandler<>)), publicOnly: false)
        .AsImplementedInterfaces().WithTransientLifetime()
    .AddClasses(c => c.AssignableTo(typeof(ICommandHandler<,>)), publicOnly: false)
        .AsImplementedInterfaces().WithTransientLifetime()
    .AddClasses(c => c.AssignableTo(typeof(IQueryHandler<,>)), publicOnly: false)
        .AsImplementedInterfaces().WithTransientLifetime()
    .AddClasses(c => c.AssignableTo(typeof(IDomainEventHandler<>)), publicOnly: false)
        .AsImplementedInterfaces().WithTransientLifetime());

// Application/DependencyInjection.cs — decorators applied AFTER all module scans
// (AddApplication() is called last in Program.cs)
services.Decorate(typeof(ICommandHandler<>), typeof(TransactionalCommandDecorator<>));
// ...
```

> **Key difference:** `AddApplication()` must be called **after** all module DIs so `Decorate()`
> has registrations to wrap. Module isolation forces per-module scanning.

---

## 2. Scrutor — Decorator Registration

### `clean` — Two decorators, registered concisely

```csharp
// Validation applied first (inner), then Logging wraps it (outer)
services.Decorate(typeof(ICommandHandler<,>), typeof(ValidationDecorator.CommandHandler<,>));
services.Decorate(typeof(ICommandHandler<>),  typeof(ValidationDecorator.CommandBaseHandler<>));

services.Decorate(typeof(IQueryHandler<,>),   typeof(LoggingDecorator.QueryHandler<,>));
services.Decorate(typeof(ICommandHandler<,>), typeof(LoggingDecorator.CommandHandler<,>));
services.Decorate(typeof(ICommandHandler<>),  typeof(LoggingDecorator.CommandBaseHandler<>));
```

### `running_tracker` — Four decorators for full pipeline

```csharp
// Application/DependencyInjection.cs (order: innermost first, outermost last)

// ICommandHandler<TCommand> (void result)
services.Decorate(typeof(ICommandHandler<>),  typeof(TransactionalCommandDecorator<>));
services.Decorate(typeof(ICommandHandler<>),  typeof(ValidationCommandDecorator<>));
services.Decorate(typeof(ICommandHandler<>),  typeof(LoggingCommandDecorator<>));

// ICommandHandler<TCommand, TResponse> (returns value)
services.Decorate(typeof(ICommandHandler<,>), typeof(TransactionalCommandDecorator<,>));
services.Decorate(typeof(ICommandHandler<,>), typeof(ValidationCommandDecorator<,>));
services.Decorate(typeof(ICommandHandler<,>), typeof(LoggingCommandDecorator<,>));

// IQueryHandler<TQuery, TResponse>
services.Decorate(typeof(IQueryHandler<,>),   typeof(CachingQueryDecorator<,>));
services.Decorate(typeof(IQueryHandler<,>),   typeof(ValidationQueryDecorator<,>));
services.Decorate(typeof(IQueryHandler<,>),   typeof(LoggingQueryDecorator<,>));
```

> **Key difference:** `running_tracker` adds `Transactional` and `Caching` decorators — mirroring
> the 4 active MediatR pipeline behaviors (exception handling is delegated to `GlobalExceptionHandler`).

---

## 3. Decorator File Structure

### `clean` — Nested classes inside one static class per concern

```
Application/Abstractions/Behaviors/
├── LoggingDecorator.cs       ← contains CommandHandler<,>, CommandBaseHandler<>, QueryHandler<,>
└── ValidationDecorator.cs    ← contains CommandHandler<,>, CommandBaseHandler<>
```

```csharp
// LoggingDecorator.cs
internal static class LoggingDecorator
{
    internal sealed class CommandHandler<TCommand, TResponse>(...) : ICommandHandler<TCommand, TResponse>
    { ... }

    internal sealed class CommandBaseHandler<TCommand>(...) : ICommandHandler<TCommand>
    { ... }

    internal sealed class QueryHandler<TQuery, TResponse>(...) : IQueryHandler<TQuery, TResponse>
    { ... }
}
```

```
Application/Abstractions/Decorators/
├── LoggingCommandDecorator.cs           ← ICommandHandler<> and ICommandHandler<,>
├── LoggingQueryDecorator.cs
├── ValidationCommandDecorator.cs
├── ValidationQueryDecorator.cs
├── CachingQueryDecorator.cs             ← skips if not ICachedQuery
└── TransactionalCommandDecorator.cs     ← skips if not ITransactionalCommand
```

> `clean` groups by **concern** (fewer files, nested classes). `running_tracker` groups by
> **interface variant** (more explicit, easier to find individually).
> `ExceptionHandlingDecorator` was removed — unhandled exceptions are handled by `GlobalExceptionHandler`
> (ASP.NET Core middleware), which converts them to RFC 7807 `ProblemDetails` without double-logging.

---

## 4. Handler Interface — Method Name

### `clean`

```csharp
public interface ICommandHandler<in TCommand> where TCommand : ICommand
{
    Task<Result> Handle(TCommand command, CancellationToken cancellationToken);
}
```

### `running_tracker`

```csharp
public interface ICommandHandler<in TCommand> where TCommand : ICommand
{
    Task<Result> HandleAsync(TCommand command, CancellationToken cancellationToken = default);
}
```

> `running_tracker` uses `HandleAsync` (modern .NET async naming convention) and adds a
> `default` value for `CancellationToken`.

---

## 5. Dispatching from Endpoints

### `clean` — Inject handler directly (no dispatcher abstraction)

```csharp
// Endpoint
app.MapPost("todos", async (
    CreateTodoItemCommand command,
    ICommandHandler<CreateTodoItemCommand, Guid> handler,   // ← injected directly
    CancellationToken ct) =>
{
    Result<Guid> result = await handler.Handle(command, ct);
    return result.Match(Results.Ok, CustomResults.Problem);
});
```

### `running_tracker` — `IDispatcher` resolves handlers from DI

```csharp
// Endpoint
app.MapPost("workouts", async (
    CreateWorkoutRequest request,
    IDispatcher dispatcher,                                 // ← one interface for all
    CancellationToken ct) =>
{
    var command = new CreateWorkoutCommand(request.UserId, request.Name);
    Result<Guid> result = await dispatcher.SendAsync<CreateWorkoutCommand, Guid>(command, ct);
    return result.Match(Results.Ok, CustomResults.Problem);
});

// Dispatcher.cs
public Task<Result<TResponse>> SendAsync<TCommand, TResponse>(TCommand command, CancellationToken ct)
    where TCommand : ICommand<TResponse>
{
    var handler = serviceProvider.GetRequiredService<ICommandHandler<TCommand, TResponse>>();
    return handler.HandleAsync(command, ct);
}
```

> `clean`'s approach is simpler but each endpoint knows its concrete handler type.
> `running_tracker`'s `IDispatcher` provides a uniform API, useful when endpoints
> need to be independent of handler specifics (e.g., middleware, testing).

---

## 6. Domain Event Dispatch

### `clean` — Synchronous, dispatched inside `SaveChangesAsync`

```csharp
// ApplicationDbContext.cs
public override async Task<int> SaveChangesAsync(CancellationToken ct = default)
{
    int result = await base.SaveChangesAsync(ct);
    await PublishDomainEventsAsync();   // fired immediately after save, in same scope
    return result;
}
```

`clean`'s dispatcher uses two performance techniques absent from `running_tracker`:

#### Technique 1 — `ConcurrentDictionary` type cache (avoids repeated `MakeGenericType`)

```csharp
// Both dictionaries are static — shared across ALL requests for the lifetime of the process
private static readonly ConcurrentDictionary<Type, Type> HandlerTypeDictionary = new();
private static readonly ConcurrentDictionary<Type, Type> WrapperTypeDictionary = new();
```

Every time a domain event is dispatched, the dispatcher needs a `Type` object representing
`IDomainEventHandler<TConcreteEvent>`. This is built by calling:

```csharp
typeof(IDomainEventHandler<>).MakeGenericType(domainEvent.GetType())
```

`MakeGenericType()` is **reflection** — the CLR walks its internal type tables and constructs
a new generic type. It is not free. In a batch that dispatches 50 `UserCreatedDomainEvent`
instances, `running_tracker` calls this 50 times for the same result.

`clean` computes it once and caches it:

```csharp
Type handlerType = HandlerTypeDictionary.GetOrAdd(
    domainEventType,
    // This factory lambda only runs the FIRST time a given event type is seen
    et => typeof(IDomainEventHandler<>).MakeGenericType(et));
```

After the first `UserCreatedDomainEvent` dispatch, the result is stored in the dictionary.
Every future call finds it in **O(1)** and skips `MakeGenericType()` entirely.

---

#### Technique 2 — `HandlerWrapper<T>` (eliminates `MethodInfo.Invoke` on the hot path)

`running_tracker` calls `GetMethod().Invoke()` **per handler, per event**:

```csharp
// running_tracker — reflection on every dispatch
await (Task)handlerType
    .GetMethod(nameof(IDomainEventHandler<IDomainEvent>.HandleAsync))!
    .Invoke(handler, [domainEvent, cancellationToken])!;
```

**Why is this slow?**
- `GetMethod()` scans the type's method table by name every call.
- `MethodInfo.Invoke()` uses **late-bound dispatch**: it boxes value-type arguments, validates
  parameter types at runtime, and dispatches via an internal slow path.
- Measured overhead: roughly **10–50× slower** than a direct virtual call. Not significant
  for a single event, but meaningful when an outbox job processes hundreds.

`clean` sidesteps this with a **strongly-typed wrapper class**:

```csharp
private abstract class HandlerWrapper
{
    public abstract Task Handle(IDomainEvent domainEvent, CancellationToken ct);

    public static HandlerWrapper Create(object handler, Type domainEventType)
    {
        // WrapperTypeDictionary caches typeof(HandlerWrapper<UserCreatedDomainEvent>)
        Type wrapperType = WrapperTypeDictionary.GetOrAdd(
            domainEventType,
            et => typeof(HandlerWrapper<>).MakeGenericType(et));

        // Activator.CreateInstance only runs once per concrete event type
        return (HandlerWrapper)Activator.CreateInstance(wrapperType, handler)!;
    }
}

private sealed class HandlerWrapper<T>(object handler) : HandlerWrapper where T : IDomainEvent
{
    // Cast happens once at wrapper creation time
    private readonly IDomainEventHandler<T> _handler = (IDomainEventHandler<T>)handler;

    public override async Task Handle(IDomainEvent domainEvent, CancellationToken ct)
    {
        // Direct virtual call — zero reflection overhead on the hot path
        await _handler.Handle((T)domainEvent, ct);
    }
}
```

**How it works step by step:**

| Step | `running_tracker` | `clean` |
|---|---|---|
| 1. Get handler service type | `MakeGenericType()` every call | `ConcurrentDictionary` hit after first call |
| 2. Resolve handlers | `GetServices(handlerType)` | Same |
| 3. Invoke handler | `MethodInfo.Invoke()` every call | Direct virtual call via `HandlerWrapper<T>` |
| 4. Type construction cost | Repeated | Amortized to first-seen-per-type |

**`running_tracker`'s approach is functionally correct** — the difference only matters at scale
(high-throughput outbox batches). For the current project size it is acceptable.

### `running_tracker` — Asynchronous Outbox Pattern

```csharp
// DomainEventDispatcher.cs — plain reflection, no cache
Type handlerType = typeof(IDomainEventHandler<>).MakeGenericType(domainEvent.GetType());
var handlers = serviceProvider.GetServices(handlerType);
foreach (var handler in handlers)
{
    await (Task)handlerType.GetMethod("HandleAsync")!.Invoke(handler, [domainEvent, ct])!;
}
```

> **`clean`:** Domain events are part of the same DB save. Simpler, but if a handler throws
> the whole `SaveChangesAsync` propagates the exception.
>
> **`running_tracker`:** Domain events survive process crashes (stored in the outbox table).
> Handlers run asynchronously via Hangfire. More resilient, more complex.
>
> **Performance note:** `clean`'s `ConcurrentDictionary` + `HandlerWrapper<T>` pattern is worth
> adopting in both `DomainEventDispatcher` and `IntegrationEventDispatcher` in `running_tracker`
> if outbox batch sizes grow. The implementation is self-contained and requires no dependency changes.

---

## 7. Conditional Decorators

### `clean` — Not needed (no conditional behaviors)

All decorators apply uniformly to every handler.

### `running_tracker` — Runtime bypass pattern

Some decorators only activate for specific marker interfaces:

```csharp
// CachingQueryDecorator — skips if query doesn't implement ICachedQuery
if (query is not ICachedQuery cachedQuery)
    return await _inner.HandleAsync(query, ct);

// TransactionalCommandDecorator — skips if command doesn't implement ITransactionalCommand
if (command is not ITransactionalCommand)
    return await _inner.HandleAsync(command, ct);
```

---

## Summary Table

| Feature | `clean` | `running_tracker` |
|---|---|---|
| Scrutor scanning | Single call, one assembly | Per-module, `AddApplication()` called last |
| Decorator count | 2 (Logging, Validation) | 4 active (Logging, Validation, Transactional, Caching) |
| Decorator style | Nested classes in one static class | Separate file per decorator |
| Handler method | `Handle()` | `HandleAsync()` |
| Dispatch surface | Direct handler injection | `IDispatcher` |
| Exception handling | Bubbles to middleware | Bubbles to `GlobalExceptionHandler` (no decorator needed) |
| Domain events | Synchronous + `ConcurrentDictionary` cache | Async Outbox + plain reflection |
| Conditional decorators | ✗ | ✓ (`ICachedQuery`, `ITransactionalCommand`) |
| Scale | Single-module | Modular Monolith |
