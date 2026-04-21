# RunTrackr

A **Modular Monolith** running tracker application built with ASP.NET Core (.NET 10), demonstrating clean architecture, Domain-Driven Design (DDD), and CQRS patterns organized into independently cohesive modules.

---

## Table of Contents

- [Overview](#overview)
- [Architecture](#architecture)
- [Project Structure](#project-structure)
- [Modules](#modules)
  - [Users Module](#users-module)
  - [Training Module](#training-module)
- [Shared Kernel](#shared-kernel)
- [Cross-Cutting Infrastructure](#cross-cutting-infrastructure)
- [API Layer](#api-layer)
- [Technology Stack](#technology-stack)
- [Getting Started](#getting-started)
- [Configuration](#configuration)
- [Testing Strategy](#testing-strategy)
- [Design Patterns](#design-patterns)
- [Adding a New Module](#adding-a-new-module)

---

## Overview

RunTrackr is a fitness tracking platform that allows users to:

- **Register** and manage their public/private profile
- **Create workout plans** with multiple typed exercises (distance-based or time-based)
- **Log activities** by completing workouts and recording distance & duration
- **Follow other users** and view their follower statistics

The application is structured as a **Modular Monolith** — a single deployable unit whose internal complexity is organized into standalone, loosely-coupled modules. Each module owns its domain model, business logic, data persistence, and integration contracts, mirroring the boundaries you would find in a full microservices architecture while avoiding distributed systems complexity.

---

## Architecture

```
┌─────────────────────────────────────────────────────┐
│                     Web.Api                         │
│  (Minimal API Endpoints, Versioning, Swagger, DI)   │
└────────┬────────────────────────┬───────────────────┘
         │                        │
         ▼                        ▼
┌─────────────────┐    ┌──────────────────────┐
│  Users Module   │    │  Training Module     │
│                 │    │                      │
│  Domain         │    │  Domain              │
│  Application    │    │  Application         │
│  Infrastructure │    │  Infrastructure      │
│  (Api handler)  │    │                      │
└────────┬────────┘    └──────────┬───────────┘
         │                        │
         └──────────┬─────────────┘
                    ▼
         ┌──────────────────────┐
         │    Shared Kernel     │
         │  (Result, Entity,    │
         │   Error, Events)     │
         └──────────────────────┘
                    │
                    ▼
         ┌──────────────────────┐
         │    Infrastructure    │
         │  (DB, Cache, Events, │
         │   Blob, Jobs, Logs)  │
         └──────────────────────┘
```

### Architectural Principles

| Principle | Implementation |
|---|---|
| **Modular Monolith** | Two independent modules (Users, Training) deployed as a single unit |
| **Domain-Driven Design** | Rich domain entities, value objects, domain events, and domain services |
| **CQRS** | Commands and Queries separated via custom `IDispatcher`, `ICommandHandler`, `IQueryHandler` |
| **Clean Architecture** | Strict layer dependency rules enforced by architecture tests |
| **Result Pattern** | All domain operations return `Result<T>` — no exceptions for business failures |
| **Outbox Pattern** | Domain events durably published via persisted outbox messages |

---

## Project Structure

```
running_tracker/
├── src/
│   ├── SharedKernel/                  # Base types shared across all modules
│   ├── Application/                   # Cross-module application abstractions & behaviors
│   ├── Infrastructure/                # Shared infrastructure (DB, cache, blob, messaging)
│   ├── Web.Api/                       # ASP.NET Core entry point & API endpoints
│   └── Modules/
│       ├── Training/
│       │   ├── Modules.Training.Domain/
│       │   ├── Modules.Training.Application/
│       │   └── Modules.Training.Infrastructure/
│       └── Users/
│           ├── Modules.Users.Domain/
│           ├── Modules.Users.Application/
│           ├── Modules.Users.Infrastructure/
│           └── Modules.Users.Api/
├── tests/
│   ├── Domain.UnitTests/
│   ├── Application.UnitTests/
│   ├── Application.IntegrationTests/
│   ├── Api.FunctionalTests/
│   └── ArchitectureTests/
├── docker-compose.yml
└── Directory.Build.props
```

---

## Modules

### Users Module

**Location:** `src/Modules/Users/`

Responsible for user identity, profile management, and the social follow system.

#### Domain Model

**`User`** — The core aggregate for a registered person.

| Property | Type | Description |
|---|---|---|
| `Id` | `Guid` | Unique identifier |
| `Email` | `Email` (value object) | Validated email address |
| `Name` | `Name` (value object) | User's display name |
| `HasPublicProfile` | `bool` | Controls visibility to followers |

- Raises `UserCreatedDomainEvent` on creation.

**`Follower`** — Represents a unidirectional follow relationship between two users.

| Property | Type | Description |
|---|---|---|
| `UserId` | `Guid` | The user who is following |
| `FollowedId` | `Guid` | The user being followed |
| `CreatedOnUtc` | `DateTime` | Timestamp of the follow action |

- Raises `FollowerCreatedDomainEvent` on creation.
- Follow rules are enforced by `FollowerService` (domain service), which checks: the target user exists, their profile is public, and the relationship does not already exist.

#### Application Use Cases

| Feature | Type | Description |
|---|---|---|
| `CreateUser` | Command | Registers a new user with email and name |
| `GetUserById` | Query | Fetches a user profile by ID |
| `GetUserByEmail` | Query | Looks up a user by email address |
| `StartFollowing` | Command | Creates a follower relationship |
| `GetFollowerStats` | Query | Returns follower/following counts |
| `GetRecentFollowers` | Query | Lists the most recent followers |

#### API Endpoints

| Method | Route | Description |
|---|---|---|
| `POST` | `/api/v1/users` | Register new user |
| `GET` | `/api/v1/users/{id}` | Get user by ID |
| `POST` | `/api/v1/users/{id}/follow` | Start following a user |
| `GET` | `/api/v1/users/{id}/followers/stats` | Get follower statistics |
| `GET` | `/api/v1/users/{id}/followers/recent` | Get recent followers |

---

### Training Module

**Location:** `src/Modules/Training/`

Responsible for workout management, exercise tracking, and completed activity logging.

#### Domain Model

**`Workout`** — A named collection of exercises for a user.

| Property | Type | Description |
|---|---|---|
| `Id` | `Guid` | Unique identifier |
| `UserId` | `Guid` | Owner of the workout |
| `Name` | `string` | Workout plan name |
| `Exercises` | `List<Exercise>` | All exercises in the plan |

Operations: `AddExercise`, `RemoveExercise`, `ClearExercises`

**`Exercise`** — A single exercise within a workout (child entity).

| Property | Type | Description |
|---|---|---|
| `WorkoutId` | `Guid` | Parent workout reference |
| `ExerciseType` | `ExerciseType` (enum) | Type of exercise (e.g., Running, Cycling) |
| `TargetType` | `TargetType` (enum) | Either `Distance` or `Time` |
| `Distance` | `Distance?` (value object) | Required when `TargetType = Distance` |
| `Duration` | `TimeSpan?` | Required when `TargetType = Time` |

- Factory method `Exercise.Create(...)` validates that the correct measurement is provided for the chosen `TargetType`.

**`Activity`** — A completed run/workout session logged by a user.

| Property | Type | Description |
|---|---|---|
| `UserId` | `Guid` | Who completed the activity |
| `WorkoutId` | `Guid` | Which workout was used |
| `Distance` | `Distance` (value object) | Distance covered in meters |
| `Duration` | `TimeSpan` | Time taken to complete |

#### Application Use Cases

| Feature | Type | Description |
|---|---|---|
| `CreateWorkout` | Command | Creates a new named workout plan |
| `GetWorkoutById` | Query | Fetches a workout with its exercises |
| `AddExercises` | Command | Adds exercises to a workout |
| `RemoveExercise` | Command | Removes a single exercise |
| `RemoveWorkout` | Command | Deletes an entire workout |
| `CreateActivity` | Command | Logs a completed workout session |

#### API Endpoints

| Method | Route | Description |
|---|---|---|
| `POST` | `/api/v1/workouts` | Create a new workout |
| `GET` | `/api/v1/workouts/{id}` | Get workout by ID |
| `POST` | `/api/v1/workouts/{id}/exercises` | Add exercises to workout |
| `DELETE` | `/api/v1/workouts/{id}/exercises/{exerciseId}` | Remove an exercise |
| `DELETE` | `/api/v1/workouts/{id}` | Delete a workout |
| `POST` | `/api/v1/activities` | Log a completed activity |

---

## Shared Kernel

**Location:** `src/SharedKernel/`

Provides the foundational building blocks used across **all** modules. Modules depend on this library but never on each other.

| Type | Purpose |
|---|---|
| `Entity` | Base class for domain entities. Holds domain event collection via `Raise()`. |
| `Result` / `Result<T>` | Railway-oriented return type for all domain operations. Carries `Error` on failure. |
| `Error` | Immutable record with `Code` and `Description`. Includes `Error.None` constant. |
| `ErrorType` | Enum categorizing errors: `Failure`, `Validation`, `NotFound`, `Conflict`. |
| `ValidationError` | Specialized error for FluentValidation failures. |
| `IDomainEvent` | Marker interface for domain events raised by aggregate roots. |
| `IDateTimeProvider` | Abstraction over `DateTime.UtcNow` for testability. |
| `Ensure` | Guard clause helper — throws on null/empty inputs. |

---

## Cross-Cutting Infrastructure

**Location:** `src/Infrastructure/`

Implements shared technical concerns consumed by the entire application.

### Database

- **PostgreSQL 17** via **Npgsql** and **Dapper** for raw SQL queries (read side)
- Each module has its **own EF Core `DbContext`** (separate schema isolation)
- `IDbConnectionFactory` abstracts raw connection creation for Dapper queries
- Migrations are applied automatically on startup in development

### Caching

- **Redis 7** via `StackExchange.Redis`
- `ICacheService` wraps `IDistributedCache` with generic `GetOrCreateAsync<T>` logic
- `CachingQueryDecorator` automatically caches responses for queries implementing `ICachedQuery<T>`

### Event Bus & Outbox Pattern

- Domain events are captured in `Entity.DomainEvents` and serialized into the **Outbox** table by `InsertOutboxMessagesInterceptor` (EF Core SaveChanges interceptor)
- A background processor (Hangfire job) polls the outbox on a 15-second schedule and dispatches events via `InMemoryMessageQueue`
- `IEventBus` dispatches **Integration Events** for cross-module communication

### Background Jobs

- **Hangfire** with **PostgreSQL** storage
- Hangfire Dashboard available at `/hangfire` in Development mode
- Outbox processor schedule configured via `BackgroundJobs:Outbox:Schedule` (cron)

### Blob Storage

- **Azure Blob Storage** (Azurite locally)
- `IBlobService` for file upload/download operations

### Logging & Observability

- **Serilog** with Console + **Seq** sinks
- Request context logging middleware enriches logs with correlation IDs
- Health checks endpoint at `/health` covering PostgreSQL and Redis

### Decorator Pipeline

Cross-cutting concerns are applied via the **Decorator pattern** using [Scrutor](https://github.com/khellang/Scrutor)'s `.Decorate()`. Decorators wrap handlers registered by each module's Scrutor scan. `AddApplication()` is intentionally called **after** all module DIs in `Program.cs` so decorators have handlers to wrap.

> **Unhandled exceptions** are left to bubble up to `GlobalExceptionHandler` (ASP.NET Core middleware), which converts them to RFC 7807 `ProblemDetails`. No duplicate logging or re-throw needed.

#### Execution order (outermost → innermost)

| Decorator | Applies To | Purpose |
|---|---|---|
| `LoggingDecorator` | Commands + Queries | Logs request name, duration, success/failure |
| `ValidationDecorator` | Commands + Queries | Runs FluentValidation; short-circuits on failures |
| `TransactionalCommandDecorator` | Commands only | Wraps `ITransactionalCommand` in a DB transaction |
| `CachingQueryDecorator` | Queries only | Returns cached response for `ICachedQuery<T>` queries |

```csharp
// Program.cs — order matters: modules first, then AddApplication()
builder.Services
    .AddUsersApplication()        // Scrutor scans: registers ICommandHandler, IQueryHandler
    .AddTrainingApplication()     // Scrutor scans: registers ICommandHandler, IQueryHandler
    .AddApplication()             // Scrutor Decorate(): wraps all registered handlers
    ...
```

---

## API Layer

**Location:** `src/Web.Api/`

A minimal-API host project that wires everything together.

### Key Characteristics

- **Minimal APIs** with `IEndpoint` interface — each endpoint class self-registers
- **API Versioning** via URL segment (`/api/v{version}/...`), defaulting to `v1`
- **Swagger / OpenAPI** with per-version documentation, available in Development
- **Global Exception Handler** (`GlobalExceptionHandler`) converts unhandled exceptions to RFC 7807 `ProblemDetails`
- **`CustomResults.Problem`** — extension that maps `Result` errors to the correct HTTP status code using `ErrorType`

### Endpoint Registration

```csharp
// Each endpoint implements IEndpoint, injects IDispatcher, and self-registers
public sealed class Create : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("workouts", async (Request request, IDispatcher dispatcher, ...) =>
        {
            var command = new CreateWorkoutCommand(request.UserId, request.Name);
            Result<Guid> result = await dispatcher.SendAsync<CreateWorkoutCommand, Guid>(command, ct);
            return result.Match(Results.Ok, CustomResults.Problem);
        })
        .WithTags(Tags.Workouts);
    }
}

// Discovered via reflection at startup
builder.Services.AddEndpoints(Assembly.GetExecutingAssembly());
app.MapEndpoints(versionedGroup);
```

### IDispatcher

`IDispatcher` is a thin facade over DI — it resolves the correct handler from the container and calls `HandleAsync()`. This keeps endpoints decoupled from concrete handler types.

```csharp
public interface IDispatcher
{
    Task<Result> SendAsync<TCommand>(TCommand command, CancellationToken ct = default)
        where TCommand : ICommand;

    Task<Result<TResponse>> SendAsync<TCommand, TResponse>(TCommand command, CancellationToken ct = default)
        where TCommand : ICommand<TResponse>;

    Task<Result<TResponse>> QueryAsync<TQuery, TResponse>(TQuery query, CancellationToken ct = default)
        where TQuery : IQuery<TResponse>;
}
```

---

## Technology Stack

| Category | Technology |
|---|---|
| **Runtime** | .NET 10 |
| **Web Framework** | ASP.NET Core Minimal APIs |
| **ORM** | Entity Framework Core (write side) |
| **Micro-ORM** | Dapper (read side / queries) |
| **Database** | PostgreSQL 17 |
| **Caching** | Redis 7 |
| **Messaging** | In-Memory Queue + Outbox Pattern |
| **Background Jobs** | Hangfire (PostgreSQL storage) |
| **Blob Storage** | Azure Blob Storage / Azurite |
| **CQRS Dispatching** | Custom `IDispatcher` + Scrutor (replaces MediatR) |
| **Validation** | FluentValidation |
| **Logging** | Serilog + Seq |
| **API Documentation** | Swagger / OpenAPI (Asp.Versioning) |
| **Static Analysis** | SonarAnalyzer.CSharp |
| **Containerization** | Docker / Docker Compose |

---

## Getting Started

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Docker Desktop](https://www.docker.com/products/docker-desktop/)

### Running with Docker Compose

```bash
# Start all infrastructure services + API
docker compose up -d
```

This spins up:

| Service | Container Name | Port(s) |
|---|---|---|
| API | `runtrackr.api` | `5000`, `5001` |
| PostgreSQL | `runtrackr.database` | `5432` |
| Seq (log viewer) | `runtrackr.seq` | `5341`, `8081` |
| Redis | `runtrackr.redis` | `6379` |
| Azurite (blob) | `runtrackr.blob-storage` | `10000` |

### Running Locally (Development)

```bash
# Start only infrastructure services
docker compose up runtrackr-database runtrackr-seq runtrackr-redis runtrackr-blob-storage -d

# Run the API (migrations apply automatically)
cd src/Web.Api
dotnet run
```

### Development URLs

| Resource | URL |
|---|---|
| Swagger UI | `https://localhost:5001/swagger` |
| Hangfire Dashboard | `https://localhost:5001/hangfire` |
| Health Check | `https://localhost:5001/health` |
| Seq Log Viewer | `http://localhost:8081` |

---

## Configuration

All connection strings are configured in `appsettings.Development.json`:

```json
{
  "ConnectionStrings": {
    "Database": "Host=runtrackr-database;Port=5432;Database=runtrackr;Username=postgres;Password=postgres",
    "Cache": "runtrackr.redis:6379",
    "BlobStorage": "UseDevelopmentStorage=true;DevelopmentStorageProxyUri=http://runtrackr-blob-storage;"
  },
  "BackgroundJobs": {
    "Outbox": {
      "Schedule": "0/15 * * * * *"
    }
  }
}
```

---

## Testing Strategy

The project maintains five distinct test projects:

| Project | Type | Purpose |
|---|---|---|
| `Domain.UnitTests` | Unit | Tests domain entity logic, value objects, and business rules in isolation |
| `Application.UnitTests` | Unit | Tests command/query handlers with mocked dependencies |
| `Application.IntegrationTests` | Integration | Tests handlers against a real PostgreSQL database (Testcontainers) |
| `Api.FunctionalTests` | Functional | End-to-end HTTP tests against a running `WebApplicationFactory` |
| `ArchitectureTests` | Architecture | Enforces layer dependency rules using NetArchTest |

### Architecture Rules (enforced by tests)

- `Domain` projects must **not** reference `Application` or `Infrastructure`
- `Application` projects must **not** reference `Infrastructure`
- Modules must **not** reference each other directly (cross-module calls go via events or contracts)

---

## Design Patterns

### Result Pattern

All domain and application operations return `Result` or `Result<T>` instead of throwing exceptions for predictable failures:

```csharp
Result<Exercise> result = Exercise.Create(workoutId, exerciseType, targetType, distance, duration);

if (result.IsFailure)
{
    return result; // propagates error without exceptions
}
```

### Domain Events

Domain entities raise events via `Entity.Raise()`. These are captured by EF Core interceptors and stored in the Outbox for reliable asynchronous processing:

```csharp
// In User.Create:
user.Raise(new UserCreatedDomainEvent(user.Id));

// In Follower.Create:
follower.Raise(new FollowerCreatedDomainEvent(userId, followedId));
```

### Outbox Pattern

Ensures that domain events are never lost even if event processing fails mid-flight. The interceptor saves events to the database in the same transaction as the aggregate, and a Hangfire job processes them asynchronously.

### CQRS with Scrutor + Decorator

Commands mutate state; Queries read state. All handlers implement `ICommandHandler<TCommand>` or `IQueryHandler<TQuery, TResponse>` and are registered via **Scrutor** assembly scanning. Cross-cutting concerns (logging, validation, caching, transactions) are layered on via Scrutor's `Decorate()` — the same concept as MediatR pipeline behaviors, but using standard .NET DI with no third-party mediator dependency.

See [`docs/migration-mediatr-to-scrutor.md`](docs/migration-mediatr-to-scrutor.md) for the full migration guide and [`docs/compare-scrutor-decorator-approaches.md`](docs/compare-scrutor-decorator-approaches.md) for a comparison with a single-module clean architecture implementation of the same pattern.

---

## Adding a New Module

Adding a module follows a consistent 10-step pattern: scaffold projects via the CLI, configure project references, build the Domain layer, wire the DbContext, implement Application use cases and validators, register with Scrutor, expose API endpoints, and wire into `Program.cs`.

See the full step-by-step guide with code examples and PowerShell commands in:

👉 [`docs/how-to-add-module.md`](docs/how-to-add-module.md)

Commands mutate state; Queries read state. Each has its own pipeline behavior chain for concerns like validation, caching, and transactions applied only where relevant.


### Setup

```bash
# Start all infrastructure services + API
docker compose up -d runtrackr-database runtrackr-seq runtrackr-redis runtrackr-blob-storage
```
