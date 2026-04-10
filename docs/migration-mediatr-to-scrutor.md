# Migration: MediatR → Scrutor + Decorator Pattern

## Context

The project originally used MediatR v12.5.0 for two responsibilities:
1. **Command/Query dispatching** — `ISender.Send()` from endpoints
2. **Pipeline behaviors** — cross-cutting concerns (logging, validation, caching, transactions)

MediatR v12+ introduced commercial licensing requirements for larger organizations. This migration removes MediatR entirely and replaces it with:

- **Scrutor** (MIT license) — for assembly scanning and open-generic `.Decorate<>()` chaining
- **Custom `IDispatcher`** — replaces `ISender` as the dispatch surface for endpoints
- **Decorator classes** — replace the 4 active pipeline behaviors
  > Exception handling is delegated to `GlobalExceptionHandler` (ASP.NET Core middleware) — no decorator needed.

## Architecture After Migration

```
Endpoint → IDispatcher.SendAsync(command)
             └─ resolves ICommandHandler<TCommand> from DI
                  │
                  ▼  (Scrutor decorator chain, outermost to innermost)
           LoggingCommandDecorator
           ValidationCommandDecorator
           TransactionalCommandDecorator   ← skips if not ITransactionalCommand
                  │
                  ▼
           Actual Handler

Endpoint → IDispatcher.QueryAsync<TQuery, TResponse>(query)
             └─ resolves IQueryHandler<TQuery, TResponse> from DI
                  │
                  ▼
           LoggingQueryDecorator
           ValidationQueryDecorator
           CachingQueryDecorator           ← skips if not ICachedQuery
                  │
                  ▼
           Actual Handler

OutboxJob → IDomainEventDispatcher.DispatchAsync(domainEvent)
             └─ resolves IEnumerable<IDomainEventHandler<T>> via reflection + DI
                  └─ calls each handler

IntegrationEventProcessorJob → IIntegrationEventDispatcher.DispatchAsync(integrationEvent)
             └─ resolves IEnumerable<IIntegrationEventHandler<T>> via reflection + DI
                  └─ calls each handler

Unhandled exceptions → GlobalExceptionHandler (ASP.NET Core middleware)
             └─ logs once → returns RFC 7807 ProblemDetails (500)
```

## Files Changed

### Removed
- `MediatR` NuGet package from `Application.csproj`
- `MediatR.Contracts` NuGet package from `SharedKernel.csproj`
- All 5 pipeline behavior files in `Application/Abstractions/Behaviors/`

### Added
- `Scrutor` NuGet package to `Application.csproj`
- `Application/Abstractions/Messaging/IDispatcher.cs`
- `Application/Abstractions/Events/IIntegrationEventHandler.cs`
- `Application/Abstractions/Events/IDomainEventHandler.cs`
- `Application/Abstractions/Events/IDomainEventDispatcher.cs`
- `Application/Abstractions/Events/IIntegrationEventDispatcher.cs`
- `Application/Abstractions/Decorators/` — **6 decorator files**:
  - `LoggingCommandDecorator.cs`, `LoggingQueryDecorator.cs`
  - `ValidationCommandDecorator.cs`, `ValidationQueryDecorator.cs`
  - `CachingQueryDecorator.cs`, `TransactionalCommandDecorator.cs`
- `Application/Dispatcher.cs`
- `Infrastructure/Events/DomainEventDispatcher.cs`
- `Infrastructure/Events/IntegrationEventDispatcher.cs`

### Modified (~35 files)
#### Core Abstractions
- `SharedKernel/IDomainEvent.cs` — removed `INotification` base
- `Application/Abstractions/Messaging/ICommand.cs` — removed `IRequest<>` base
- `Application/Abstractions/Messaging/IQuery.cs` — removed `IRequest<>` base
- `Application/Abstractions/Messaging/ITransactionalCommand.cs` — removed `IRequest<>` base
- `Application/Abstractions/Messaging/ICommandHandler.cs` — removed `IRequestHandler<>`, added `HandleAsync()`
- `Application/Abstractions/Messaging/IQueryHandler.cs` — removed `IRequestHandler<>`, added `HandleAsync()`
- `Application/Abstractions/Events/IIntegrationEvent.cs` — removed `INotification` base

#### DI Registration
- `Application/DependencyInjection.cs` — replaced `AddMediatR()` with Scrutor scan + Decorate chain
- `Modules.Users.Application/DependencyInjection.cs` — replaced `AddMediatR()` with Scrutor scan
- `Modules.Training.Application/DependencyInjection.cs` — replaced `AddMediatR()` with Scrutor scan
- `Infrastructure/DependencyInjection.cs` — registered `IDomainEventDispatcher`

#### Handlers (method rename: `Handle` → `HandleAsync`)
- `CreateWorkoutCommandHandler`, `RemoveWorkoutCommandHandler`, `AddExercisesCommandHandler`, `RemoveExerciseCommandHandler`, `GetWorkoutByIdQueryHandler`, `CreateActivityCommandHandler` (Training module)
- `CreateUserCommandHandler`, `StartFollowingCommandHandler`, `GetUserByIdQueryHandler`, `GetUserByEmailQueryHandler`, `GetRecentFollowersQueryHandler`, `GetFollowerStatsQueryHandler` (Users module)
- `FollowerCreatedDomainEventHandler` — implements `IDomainEventHandler<>`, uses `IDispatcher`
- `WorkoutRemovedIntegrationEventHandler` — implements `IIntegrationEventHandler<>`

#### Outbox Jobs
- `Modules.Users.Infrastructure/Outbox/ProcessOutboxMessagesJob.cs` — `IPublisher` → `IDomainEventDispatcher`
- `Modules.Training.Infrastructure/Outbox/ProcessOutboxMessagesJob.cs` — `IPublisher` → `IDomainEventDispatcher`
- `Infrastructure/Events/IntegrationEventProcessorJob.cs` — `IPublisher` → `IIntegrationEventDispatcher`

#### Endpoints (11 files) — `ISender`/`sender.Send()` → `IDispatcher`/`dispatcher.SendAsync()` / `dispatcher.QueryAsync()`

## Key Design Notes

### Conditional Decorators
MediatR used generic constraints (`where TRequest : ICachedQuery`) to activate behaviors selectively.
Scrutor decorators apply to **all** registrations of the open generic type. Conditional logic is handled at runtime:

```csharp
// CachingQueryDecorator — only activates if query implements ICachedQuery
if (query is not ICachedQuery cachedQuery)
    return await _inner.HandleAsync(query, ct); // passthrough

// TransactionalCommandDecorator — only activates if command implements ITransactionalCommand
if (command is not ITransactionalCommand)
    return await _inner.HandleAsync(command, ct); // passthrough
```

### Domain Event Dispatch (Outbox)
The outbox deserializes domain events at runtime as `IDomainEvent` (polymorphic JSON). The `DomainEventDispatcher` resolves the correct generic handler type via reflection:

```csharp
Type handlerType = typeof(IDomainEventHandler<>).MakeGenericType(domainEvent.GetType());
var handlers = _serviceProvider.GetServices(handlerType);
```

### IDispatcher Query API
Because C# cannot always infer both generic parameters, queries require explicit type args:

```csharp
// Commands (TCommand inferred)
await dispatcher.SendAsync(new CreateWorkoutCommand(...), ct);

// Queries (both types explicit)
await dispatcher.QueryAsync<GetUserByIdQuery, UserResponse>(new GetUserByIdQuery(id), ct);
```
