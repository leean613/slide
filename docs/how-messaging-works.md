# How Messaging Works

This document explains the two event pipelines registered by `AddMessaging()` in `Infrastructure/DependencyInjection.cs`.

```csharp
private static void AddMessaging(IServiceCollection services)
{
    services.AddSingleton<InMemoryMessageQueue>();
    services.AddTransient<IEventBus, EventBus>();
    services.AddSingleton<IDomainEventDispatcher, DomainEventDispatcher>();
    services.AddSingleton<IIntegrationEventDispatcher, IntegrationEventDispatcher>();
    services.AddHostedService<IntegrationEventProcessorJob>();
}
```

It wires two completely separate pipelines — one for **Domain Events** (within a module) and one for **Integration Events** (across modules).

---

## Quick Comparison

| | Domain Events | Integration Events |
|--|--------------|-------------------|
| **Scope** | Within one module | Across modules |
| **Transport** | DB outbox table (Hangfire) | In-memory `Channel<T>` |
| **Durability** | ✅ Survives app restarts | ❌ Lost if app crashes before processing |
| **When fired** | Aggregate calls `Raise()` | Command handler calls `IEventBus.PublishAsync()` |
| **Dispatcher** | `IDomainEventDispatcher` | `IIntegrationEventDispatcher` |
| **Handler interface** | `IDomainEventHandler<T>` | `IIntegrationEventHandler<T>` |

---

## Pipeline 1 — Domain Events

Used to react to things that happened **inside the same module's aggregate**.
Domain events are durable — written to the outbox table in the same DB transaction as the command.

### Flow

```
Aggregate.Raise(event)
    → EF Core interceptor serializes event → outbox_messages table
       (same transaction as the command — guaranteed delivery)
    → Hangfire polls outbox_messages every 15 seconds
    → IDomainEventDispatcher.DispatchAsync(event)
    → IDomainEventHandler<TEvent>.HandleAsync(event)
```

### Step 1 — Define the domain event (Domain layer)

```csharp
// Modules.Users.Domain/Followers/FollowerCreatedDomainEvent.cs
public sealed record FollowerCreatedDomainEvent(Guid UserId, Guid FollowedId) : IDomainEvent;
```

### Step 2 — Aggregate raises the event

```csharp
// Modules.Users.Domain/Followers/Follower.cs
public static Follower Create(Guid userId, Guid followedId)
{
    var follower = new Follower(Guid.NewGuid(), userId, followedId);

    follower.Raise(new FollowerCreatedDomainEvent(userId, followedId));  // ← raises event

    return follower;
}
```

`Raise()` appends the event to the aggregate's `DomainEvents` collection.
The EF Core `InsertOutboxMessagesInterceptor` picks it up on `SaveChangesAsync` and persists it to the `outbox_messages` table in the same transaction.

### Step 3 — Hangfire processes the outbox

```csharp
// Modules.Users.Infrastructure/Outbox/ProcessOutboxMessagesJob.cs
IDomainEvent domainEvent = JsonConvert.DeserializeObject<IDomainEvent>(
    outboxMessage.Content,
    JsonSerializerSettings)!;   // TypeNameHandling.All preserves concrete type

await _dispatcher.DispatchAsync(domainEvent);
```

### Step 4 — Dispatcher resolves and calls all handlers

```csharp
// Infrastructure/Events/DomainEventDispatcher.cs
Type handlerType = typeof(IDomainEventHandler<>).MakeGenericType(domainEvent.GetType());
IEnumerable<object> handlers = serviceProvider.GetServices(handlerType);

foreach (object handler in handlers)
{
    await (Task)handlerType
        .GetMethod(nameof(IDomainEventHandler<IDomainEvent>.HandleAsync))!
        .Invoke(handler, [domainEvent, cancellationToken])!;
}
```

Uses reflection to call `HandleAsync` so it works with any concrete event type at runtime.

### Step 5 — Handler reacts (Application layer)

```csharp
// Modules.Users.Application/Followers/StartFollowing/FollowerCreatedDomainEventHandler.cs
internal sealed class FollowerCreatedDomainEventHandler(
    IDispatcher dispatcher,
    INotificationService notificationService) : IDomainEventHandler<FollowerCreatedDomainEvent>
{
    public async Task HandleAsync(FollowerCreatedDomainEvent domainEvent, CancellationToken cancellationToken = default)
    {
        // Query the user who started following
        Result<UserResponse> result = await dispatcher.QueryAsync<GetUserByIdQuery, UserResponse>(
            new GetUserByIdQuery(domainEvent.UserId), cancellationToken);

        if (result.IsFailure)
            throw new UserNotFoundException(domainEvent.UserId);

        // Send a push notification to the followed user
        await notificationService.SendAsync(
            domainEvent.FollowedId,
            $"{result.Value.Name} started following you!",
            cancellationToken);
    }
}
```

### Register the handler

Domain event handlers are auto-registered by Scrutor in the module's `DependencyInjection.cs`:

```csharp
// Modules.Users.Application/DependencyInjection.cs
services.Scan(scan => scan
    .FromAssemblies(typeof(DependencyInjection).Assembly)
    .AddClasses(c => c.AssignableTo(typeof(IDomainEventHandler<>)), publicOnly: false)
        .AsImplementedInterfaces()
        .WithTransientLifetime());
```

No manual registration is needed — just implement `IDomainEventHandler<TEvent>` and Scrutor finds it.

---

## Pipeline 2 — Integration Events

Used when **one module must notify another module** about something — without a direct code dependency between them.
Integration events use an in-memory `Channel<T>` (from `System.Threading.Channels`).

### Flow

```
Command handler → IEventBus.PublishAsync(event)
    → InMemoryMessageQueue.Writer.WriteAsync(event)
    → IntegrationEventProcessorJob (BackgroundService) reads from channel
    → IIntegrationEventDispatcher.DispatchAsync(event)
    → IIntegrationEventHandler<TEvent>.HandleAsync(event)
```

### Step 1 — Define the integration event

```csharp
// Modules.Training.Application/Workouts/Remove/WorkoutRemovedIntegrationEvent.cs
public sealed record WorkoutRemovedIntegrationEvent(Guid Id, Guid WorkoutId) : IntegrationEvent(Id);
```

Integration events inherit from `IntegrationEvent` (carries an `Id` for idempotency).

### Step 2 — Command handler publishes after writing to DB

```csharp
// RemoveWorkoutCommandHandler.cs
workoutRepository.Remove(workout);

await unitOfWork.SaveChangesAsync(cancellationToken);
await cacheService.RemoveAsync(WorkoutCacheKeys.ById(request.WorkoutId), cancellationToken);

// Notify other modules
await eventBus.PublishAsync(
    new WorkoutRemovedIntegrationEvent(Guid.NewGuid(), workout.Id),
    cancellationToken);
```

### Step 3 — `EventBus` writes to the in-memory channel

```csharp
// Infrastructure/Events/EventBus.cs
internal sealed class EventBus(InMemoryMessageQueue queue) : IEventBus
{
    public async Task PublishAsync<T>(T integrationEvent, CancellationToken cancellationToken = default)
        where T : class, IIntegrationEvent
    {
        await queue.Writer.WriteAsync(integrationEvent, cancellationToken);
    }
}
```

`InMemoryMessageQueue` wraps a `Channel<IIntegrationEvent>` — a high-performance, thread-safe producer/consumer queue:

```csharp
// Infrastructure/Events/InMemoryMessageQueue.cs
private readonly Channel<IIntegrationEvent> _channel = Channel.CreateUnbounded<IIntegrationEvent>();

public ChannelReader<IIntegrationEvent> Reader => _channel.Reader;
public ChannelWriter<IIntegrationEvent> Writer => _channel.Writer;
```

### Step 4 — `IntegrationEventProcessorJob` consumes and dispatches

Runs as a `BackgroundService` for the lifetime of the application:

```csharp
// Infrastructure/Events/IntegrationEventProcessorJob.cs
protected override async Task ExecuteAsync(CancellationToken stoppingToken)
{
    await foreach (IIntegrationEvent integrationEvent in queue.Reader.ReadAllAsync(stoppingToken))
    {
        try
        {
            await dispatcher.DispatchAsync(integrationEvent, stoppingToken);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Something went wrong! {IntegrationEventId}", integrationEvent.Id);
        }
    }
}
```

The `await foreach` loop blocks asynchronously until a new event arrives — no polling, no timer.

### Step 5 — Handler in any module reacts

```csharp
// Modules.Training.Application/Workouts/Remove/WorkoutRemovedIntegrationEventHandler.cs
internal sealed class WorkoutRemovedIntegrationEventHandler
    : IIntegrationEventHandler<WorkoutRemovedIntegrationEvent>
{
    public async Task HandleAsync(WorkoutRemovedIntegrationEvent integrationEvent, CancellationToken cancellationToken = default)
    {
        // e.g. clean up activities linked to this workout
        // currently a placeholder — real logic goes here
        await Task.Delay(1000, cancellationToken);
    }
}
```

### Register the handler

Integration event handlers are also auto-registered by Scrutor:

```csharp
services.Scan(scan => scan
    .FromAssemblies(typeof(DependencyInjection).Assembly)
    .AddClasses(c => c.AssignableTo(typeof(IIntegrationEventHandler<>)), publicOnly: false)
        .AsImplementedInterfaces()
        .WithTransientLifetime());
```

Any module that registers a handler for `WorkoutRemovedIntegrationEvent` will receive it — the Training module that published it has no knowledge of who subscribes.

---

## How to Add a New Domain Event

1. Define the event record in the **Domain** layer:
   ```csharp
   public sealed record UserProfileUpdatedDomainEvent(Guid UserId) : IDomainEvent;
   ```

2. Call `Raise()` inside the aggregate's domain method:
   ```csharp
   user.Raise(new UserProfileUpdatedDomainEvent(user.Id));
   ```

3. Add a handler in the **Application** layer:
   ```csharp
   internal sealed class UserProfileUpdatedDomainEventHandler(ICacheService cache)
       : IDomainEventHandler<UserProfileUpdatedDomainEvent>
   {
       public Task HandleAsync(UserProfileUpdatedDomainEvent domainEvent, CancellationToken cancellationToken = default)
           => cache.RemoveAsync(UserCacheKeys.ById(domainEvent.UserId), cancellationToken);
   }
   ```

Scrutor auto-discovers it — no DI registration needed.

---

## How to Add a New Integration Event

1. Define the event in the **publishing module's** Application layer:
   ```csharp
   public sealed record ActivityCompletedIntegrationEvent(Guid Id, Guid UserId, int DistanceInMeters)
       : IntegrationEvent(Id);
   ```

2. Publish from the command handler after saving:
   ```csharp
   await eventBus.PublishAsync(
       new ActivityCompletedIntegrationEvent(Guid.NewGuid(), activity.UserId, activity.Distance.Value),
       cancellationToken);
   ```

3. Subscribe from **any other module** by implementing `IIntegrationEventHandler<T>`:
   ```csharp
   // Modules.Notifications.Application — reacts to Training module's event
   internal sealed class ActivityCompletedIntegrationEventHandler(INotificationService notifications)
       : IIntegrationEventHandler<ActivityCompletedIntegrationEvent>
   {
       public Task HandleAsync(ActivityCompletedIntegrationEvent e, CancellationToken ct)
           => notifications.SendAsync(e.UserId, $"You ran {e.DistanceInMeters}m — great work!", ct);
   }
   ```

The Training module never references `Modules.Notifications.*` — the contract is only the shared event record.

---

## ⚠️ Known Limitation: Integration Events are Not Durable

The `InMemoryMessageQueue` is process-local. If the app crashes between `PublishAsync` and the `BackgroundService` processing it, the integration event is lost.

For production durability, replace `EventBus` with a real message broker implementation behind the same `IEventBus` interface:

```csharp
// Example: swap to RabbitMQ without changing any command handler code
services.AddTransient<IEventBus, RabbitMqEventBus>();
```

Domain events are **not affected** — they use the outbox pattern which is always durable.
