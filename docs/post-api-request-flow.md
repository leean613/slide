# POST API Request Flow — Step by Step

Using **`POST /api/v1/users`** (Register a new user) as the concrete example.

---

## Overview

```
HTTP Request
    │
    ▼
1.  Minimal API Endpoint        (Web.Api)
    │  maps route → builds command → calls IDispatcher
    ▼
2.  IDispatcher                 (Application)
    │  resolves handler from DI
    ▼
3.  LoggingCommandDecorator     (Application.Abstractions.Decorators)
    │  logs "Processing command..."
    ▼
4.  ValidationCommandDecorator  (Application.Abstractions.Decorators)
    │  runs FluentValidation → short-circuits on failure
    ▼
5.  TransactionalCommandDecorator (Application.Abstractions.Decorators)
    │  wraps in DB transaction if command : ITransactionalCommand
    ▼
6.  CreateUserCommandHandler    (Modules.Users.Application)
    │  domain logic → repository → SaveChanges
    ▼
7.  User.Create()               (Modules.Users.Domain)
    │  builds entity, raises UserCreatedDomainEvent
    ▼
8.  UserRepository.Insert()     (Modules.Users.Infrastructure)
    │  context.Users.Add(user)
    ▼
9.  IUnitOfWork.SaveChangesAsync() → InsertOutboxMessagesInterceptor
    │  EF Core SaveChanges interceptor serializes domain events → outbox_messages table
    │  All persisted in ONE transaction
    ▼
10. Result<Guid> bubbles back → result.Match(Results.Ok, CustomResults.Problem)
    │
    ▼
HTTP Response (200 OK with Guid / 4xx ProblemDetails)

--- (async, later) ---

11. Hangfire job: ProcessOutboxMessagesJob
    │  polls outbox_messages → dispatches UserCreatedDomainEvent
    ▼
12. IDomainEventHandler<UserCreatedDomainEvent>
    │  e.g. send welcome email, notify other modules via IEventBus
```

---

## Step 1 — Minimal API Endpoint: `Register`
**File:** `src/Web.Api/Endpoints/Users/Register.cs`

```csharp
public class Register : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("users", async (
            CreateUserRequest request,
            IDispatcher dispatcher,
            CancellationToken cancellationToken) =>
        {
            var command = new CreateUserCommand(
                request.Email,
                request.Name,
                request.HasPublicProfile);

            Result<Guid> result = await dispatcher.SendAsync<CreateUserCommand, Guid>(command, cancellationToken);

            return result.Match(Results.Ok, CustomResults.Problem);
        })
        .WithTags(Tags.Users);
    }
}
```

**What it does:**
- Implements `IEndpoint` — discovered at startup via reflection and self-registered onto the route group.
- Maps `POST /api/v1/users` to a lambda that receives the JSON body as `CreateUserRequest`.
- Builds a `CreateUserCommand` (immutable record) from the request.
- Delegates to `IDispatcher` — the endpoint has **zero knowledge** of validation, logging, or transactions.
- Calls `result.Match(...)` to convert the domain `Result<Guid>` to either `200 OK` or an RFC 7807 `ProblemDetails` response.

**Why IEndpoint?** Every endpoint self-registers. `Program.cs` calls `app.MapEndpoints(versionedGroup)` once and scans the assembly — no manual route registration needed.

---

## Step 2 — `IDispatcher` / `Dispatcher`
**File:** `src/Application/Dispatcher.cs`

```csharp
internal sealed class Dispatcher(IServiceProvider serviceProvider) : IDispatcher
{
    public Task<Result<TResponse>> SendAsync<TCommand, TResponse>(
        TCommand command, CancellationToken cancellationToken = default)
        where TCommand : ICommand<TResponse>
    {
        ICommandHandler<TCommand, TResponse> handler =
            serviceProvider.GetRequiredService<ICommandHandler<TCommand, TResponse>>();

        return handler.HandleAsync(command, cancellationToken);
    }
}
```

**What it does:**
- A thin facade over the DI container.
- Resolves `ICommandHandler<CreateUserCommand, Guid>` from the container.
- Because decorators are applied via Scrutor, what gets resolved is actually the **outermost decorator** (Logging), not the raw handler directly.

**Why not use MediatR?** This project uses a custom `IDispatcher` + Scrutor decorators instead of MediatR to keep the pipeline explicit in code with zero magic — every cross-cutting concern is a real named class you can read and debug.

---

## Step 3 — `LoggingCommandDecorator<TCommand, TResponse>`
**File:** `src/Application/Abstractions/Decorators/LoggingCommandDecorator.cs`

```csharp
internal sealed class LoggingCommandDecorator<TCommand, TResponse>(
    ICommandHandler<TCommand, TResponse> inner,
    ILogger<LoggingCommandDecorator<TCommand, TResponse>> logger)
    : ICommandHandler<TCommand, TResponse>
    where TCommand : ICommand<TResponse>
{
    public async Task<Result<TResponse>> HandleAsync(TCommand command, CancellationToken cancellationToken)
    {
        string commandName = typeof(TCommand).Name;

        logger.LogInformation("Processing command {CommandName}", commandName); // "Processing command CreateUserCommand"

        Result<TResponse> result = await inner.HandleAsync(command, cancellationToken);

        if (result.IsSuccess)
            logger.LogInformation("Completed command {CommandName}", commandName);
        else
            logger.LogError("Completed command {CommandName} with error", commandName);

        return result;
    }
}
```

**What it does:**
- Wraps `inner` (the next decorator or real handler).
- Logs command name **before** execution and logs **success/failure** after.
- On failure: pushes `result.Error` into Serilog's `LogContext` (structured log property).

**Why a decorator?** All commands get logging for free without touching the handler. The handler is purely business logic.

---

## Step 4 — `ValidationCommandDecorator<TCommand, TResponse>`
**File:** `src/Application/Abstractions/Decorators/ValidationCommandDecorator.cs`

```csharp
internal sealed class ValidationCommandDecorator<TCommand, TResponse>(
    ICommandHandler<TCommand, TResponse> inner,
    IEnumerable<IValidator<TCommand>> validators)
    : ICommandHandler<TCommand, TResponse>
    where TCommand : ICommand<TResponse>
{
    public async Task<Result<TResponse>> HandleAsync(TCommand command, CancellationToken cancellationToken)
    {
        // Run all validators registered for this command type
        ValidationFailure[] failures = await ValidateAsync(command, cancellationToken);

        if (failures.Length > 0)
            return Result.Failure<TResponse>(CreateValidationError(failures)); // short-circuit, never calls inner

        return await inner.HandleAsync(command, cancellationToken);
    }
}
```

**Validator for `CreateUserCommand`:**

```csharp
internal sealed class CreateUserCommandValidator : AbstractValidator<CreateUserCommand>
{
    public CreateUserCommandValidator()
    {
        RuleFor(c => c.Name).NotEmpty().WithErrorCode(UserErrorCodes.CreateUser.MissingName);
        RuleFor(c => c.Email).NotEmpty().EmailAddress().WithErrorCode(UserErrorCodes.CreateUser.InvalidEmail);
    }
}
```

**What it does:**
- Resolves **all** `IValidator<CreateUserCommand>` instances registered in DI (there can be multiple).
- Runs them in parallel via `Task.WhenAll`.
- If any rule fails → returns `Result.Failure<Guid>(ValidationError)` immediately. The real handler is **never called**.
- `ValidationError` carries all individual field errors — returned to the client as `400 Bad Request` with an `errors` property in the `ProblemDetails`.

**Why inject validators here?** Validators are registered by `services.AddValidatorsFromAssembly(...)` in each module's DI. The decorator picks them up automatically — the handler never needs to know about validation.

---

## Step 5 — `TransactionalCommandDecorator<TCommand, TResponse>`
**File:** `src/Application/Abstractions/Decorators/TransactionalCommandDecorator.cs`

```csharp
internal sealed class TransactionalCommandDecorator<TCommand, TResponse>(
    ICommandHandler<TCommand, TResponse> inner, ...)
    : ICommandHandler<TCommand, TResponse>
{
    public async Task<Result<TResponse>> HandleAsync(TCommand command, CancellationToken cancellationToken)
    {
        // Only activates if the command explicitly opts-in to a transaction
        if (command is not ITransactionalCommand)
            return await inner.HandleAsync(command, cancellationToken); // pass-through

        // wrap in transaction
        Result<TResponse> response = await inner.HandleAsync(command, cancellationToken);
        return response;
    }
}
```

**What it does:**
- Guards with `command is not ITransactionalCommand` — **opt-in only**.
- `CreateUserCommand` does NOT implement `ITransactionalCommand`, so this decorator is a **pass-through** for this request.
- Commands that need cross-aggregate transactions implement `ITransactionalCommand` to activate this decorator.

---

## Step 6 — `CreateUserCommandHandler`
**File:** `src/Modules/Users/Modules.Users.Application/Users/Create/CreateUserCommandHandler.cs`

```csharp
internal sealed class CreateUserCommandHandler(
    IUserRepository userRepository,
    IUnitOfWork unitOfWork) : ICommandHandler<CreateUserCommand, Guid>
{
    public async Task<Result<Guid>> HandleAsync(CreateUserCommand command, CancellationToken cancellationToken)
    {
        // 1. Validate email as a value object
        Result<Email> emailResult = Email.Create(command.Email);
        if (emailResult.IsFailure) return Result.Failure<Guid>(emailResult.Error);

        // 2. Check email uniqueness via repository
        Email email = emailResult.Value;
        if (!await userRepository.IsEmailUniqueAsync(email))
            return Result.Failure<Guid>(UserErrors.EmailNotUnique);

        // 3. Create the domain entity
        var name = new Name(command.Name);
        var user = User.Create(email, name, command.HasPublicProfile);

        // 4. Stage for persistence
        userRepository.Insert(user);

        // 5. Commit → triggers SaveChangesInterceptor
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return user.Id;
    }
}
```

**What it does:**
- Pure business logic — no HTTP, no logging, no validation concerns.
- Validates `Email` as a **value object** (different from FluentValidation — this enforces domain rules like format).
- Checks uniqueness via `IUserRepository` (queries the DB via EF Core).
- Calls `User.Create(...)` — the domain factory method.
- Calls `SaveChangesAsync` on `IUnitOfWork` (implemented by `UsersDbContext`).

---

## Step 7 — `User.Create()` — Domain Entity
**File:** `src/Modules/Users/Modules.Users.Domain/Users/User.cs`

```csharp
public sealed class User : Entity
{
    public static User Create(Email email, Name name, bool hasPublicProfile)
    {
        var user = new User(Guid.NewGuid(), email, name, hasPublicProfile);

        user.Raise(new UserCreatedDomainEvent(user.Id)); // queues domain event

        return user;
    }
}
```

**What it does:**
- Creates the entity with a new `Guid` as ID.
- Calls `Raise(...)` (inherited from `Entity` base class) — adds `UserCreatedDomainEvent` to an in-memory list `DomainEvents`.
- The event is NOT dispatched here — it's captured later by the EF Core interceptor.

**Why raise events in the domain?** Domain events express **what just happened** in business terms. They are decoupled from how side effects are handled (email, notifications, cross-module integrations).

---

## Step 8 — `UserRepository.Insert()`
**File:** `src/Modules/Users/Modules.Users.Infrastructure/Repositories/UserRepository.cs`

```csharp
internal sealed class UserRepository(UsersDbContext context) : IUserRepository
{
    public void Insert(User user)
    {
        context.Users.Add(user); // stages the entity in EF Core's ChangeTracker, no DB call yet
    }

    public async Task<bool> IsEmailUniqueAsync(Email email)
    {
        return !await context.Users.AnyAsync(u => u.Email == email); // SELECT query
    }
}
```

**What it does:**
- `Insert` stages the entity in EF Core's `ChangeTracker` — no SQL is executed here.
- The actual `INSERT` happens when `SaveChangesAsync` is called on `IUnitOfWork`.

---

## Step 9 — `IUnitOfWork.SaveChangesAsync()` + `InsertOutboxMessagesInterceptor`
**File:** `src/Infrastructure/Outbox/InsertOutboxMessagesInterceptor.cs`

```csharp
public sealed class InsertOutboxMessagesInterceptor : SaveChangesInterceptor
{
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(...)
    {
        // Called by EF Core BEFORE writing to DB
        InsertOutboxMessages(eventData.Context);
        return base.SavingChangesAsync(...);
    }

    private static void InsertOutboxMessages(DbContext context)
    {
        var outboxMessages = context.ChangeTracker
            .Entries<Entity>()            // find all tracked entities
            .Select(e => e.Entity)
            .SelectMany(entity =>
            {
                var events = entity.DomainEvents;
                entity.ClearDomainEvents(); // clear BEFORE save
                return events;
            })
            .Select(domainEvent => new OutboxMessage(
                Guid.NewGuid(),
                domainEvent.GetType().Name,
                JsonConvert.SerializeObject(domainEvent, TypeNameHandling.All), // serialize
                DateTime.UtcNow))
            .ToList();

        context.Set<OutboxMessage>().AddRange(outboxMessages); // add to same ChangeTracker
    }
}
```

**What it does:**
- Registered as an EF Core `SaveChangesInterceptor` — runs automatically when `SaveChangesAsync` is called.
- Scans all tracked `Entity` instances for collected domain events.
- Serializes each event to JSON and creates an `OutboxMessage` row.
- Adds outbox records to the **same `ChangeTracker`** — they are saved in the **same database transaction** as the `User` insert.

**Why Outbox Pattern?** Guarantees at-least-once delivery. If the app crashes after saving the user but before sending an email, the outbox row still exists —  the Hangfire job will retry on next poll.

---

## Step 10 — Response: `result.Match(...)`

Back in the endpoint:

```csharp
return result.Match(Results.Ok, CustomResults.Problem);
```

| Outcome | HTTP Status | Body |
|---|---|---|
| `result.IsSuccess` | `200 OK` | The new `Guid` user ID |
| `ErrorType.Validation` | `400 Bad Request` | RFC 7807 ProblemDetails + `errors` array |
| `ErrorType.NotFound` | `404 Not Found` | RFC 7807 ProblemDetails |
| `ErrorType.Conflict` | `409 Conflict` | RFC 7807 ProblemDetails |
| Unhandled exception | `500 Internal Server Error` | RFC 7807 via `GlobalExceptionHandler` |

**`CustomResults.Problem`** (`src/Web.Api/Infrastructure/CustomResults.cs`) maps each `ErrorType` to the correct HTTP status code and RFC 7807 fields.

---

## Step 11 & 12 — Async: Outbox → Domain Event Handler
*(Happens ~15 seconds later via Hangfire)*

**File:** `src/Modules/Users/Modules.Users.Infrastructure/Outbox/ProcessOutboxMessagesJob.cs`

```csharp
// Hangfire runs this every 15 seconds
public async Task ProcessAsync()
{
    // SELECT unprocessed rows (up to 15), FOR UPDATE SKIP LOCKED
    IReadOnlyList<OutboxMessageResponse> outboxMessages = await GetOutboxMessagesAsync(connection, transaction);

    foreach (var outboxMessage in outboxMessages)
    {
        IDomainEvent domainEvent = JsonConvert.DeserializeObject<IDomainEvent>(outboxMessage.Content, ...);

        await _dispatcher.DispatchAsync(domainEvent); // finds and calls IDomainEventHandler

        // Mark as processed (or record error)
        await UpdateOutboxMessageAsync(connection, transaction, outboxMessage, exception);
    }

    transaction.Commit();
}
```

**What it does:**
1. Uses **Dapper** (raw SQL, read-side) to fetch unprocessed outbox rows with `FOR UPDATE SKIP LOCKED` — safe for multiple instances.
2. Deserializes the JSON back to the concrete `IDomainEvent` type using `TypeNameHandling.All`.
3. Calls `IDomainEventDispatcher.DispatchAsync(domainEvent)` — resolves `IDomainEventHandler<UserCreatedDomainEvent>` from DI and invokes it.
4. Marks each row `processed_on_utc = now`. On error: records the exception string and continues with the next message.

---

## Decorator Registration Order (Scrutor)

```csharp
// Application/DependencyInjection.cs — innermost registered first
services.Decorate(typeof(ICommandHandler<,>), typeof(TransactionalCommandDecorator<,>)); // innermost wrap
services.Decorate(typeof(ICommandHandler<,>), typeof(ValidationCommandDecorator<,>));
services.Decorate(typeof(ICommandHandler<,>), typeof(LoggingCommandDecorator<,>));       // outermost wrap
```

Scrutor's `Decorate` wraps in **reverse** — last registered = outermost. So the actual call order is:

```
Logging → Validation → Transactional → [real handler]
```

---

## Class Reference Summary

| Class | Layer | Responsibility |
|---|---|---|
| `Register` | `Web.Api` | Maps HTTP route, builds command, returns HTTP result |
| `IEndpoint` | `Web.Api` | Marker interface — enables endpoint self-registration |
| `IDispatcher` / `Dispatcher` | `Application` | Resolves handler from DI, decouples endpoint from handler |
| `CreateUserCommand` | `Modules.Users.Application` | Immutable data carrier for the use case inputs |
| `LoggingCommandDecorator` | `Application.Abstractions` | Logs command name, duration, and success/failure |
| `ValidationCommandDecorator` | `Application.Abstractions` | Runs FluentValidation, short-circuits on failure |
| `TransactionalCommandDecorator` | `Application.Abstractions` | Wraps `ITransactionalCommand` handlers in a DB transaction |
| `CreateUserCommandValidator` | `Modules.Users.Application` | FluentValidation rules for `CreateUserCommand` |
| `CreateUserCommandHandler` | `Modules.Users.Application` | Orchestrates domain logic, repository, and unit of work |
| `User` | `Modules.Users.Domain` | Aggregate root — encapsulates business rules and raises events |
| `Email`, `Name` | `Modules.Users.Domain` | Value objects — enforce domain-level format/invariant rules |
| `UserCreatedDomainEvent` | `Modules.Users.Domain` | Domain event — "something meaningful happened in the domain" |
| `UserRepository` | `Modules.Users.Infrastructure` | EF Core implementation of `IUserRepository` |
| `UsersDbContext` | `Modules.Users.Infrastructure` | EF Core `DbContext`, also implements `IUnitOfWork` |
| `InsertOutboxMessagesInterceptor` | `Infrastructure` | EF Core interceptor — serializes domain events to outbox table |
| `ProcessOutboxMessagesJob` | `Modules.Users.Infrastructure` | Hangfire job — polls outbox and dispatches domain events |
| `CustomResults` | `Web.Api` | Maps `Result` errors to RFC 7807 HTTP responses |
