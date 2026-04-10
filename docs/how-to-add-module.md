# How to Add a New Module

This guide walks through adding a **`Notifications`** module from scratch. Every step mirrors the conventions used by the existing `Users` and `Training` modules. Substitute `Notifications` with your actual module name throughout.

> All commands are **PowerShell** and must be run from the **solution root** (`running_tracker/`).

---

## Step 1 — Scaffold the projects with the CLI

```powershell
# 1a. Create the three class-library projects
dotnet new classlib -n Modules.Notifications.Domain        -o src/Modules/Notifications/Modules.Notifications.Domain        --no-restore
dotnet new classlib -n Modules.Notifications.Application   -o src/Modules/Notifications/Modules.Notifications.Application   --no-restore
dotnet new classlib -n Modules.Notifications.Infrastructure -o src/Modules/Notifications/Modules.Notifications.Infrastructure --no-restore
```

> **Why `Directory.Build.props`?**  
> `dotnet new classlib` always injects `<TargetFramework>`, `<ImplicitUsings>`, and `<Nullable>` into the generated `.csproj`.  
> Because those properties are already declared in the root `Directory.Build.props`, keeping them in each project file causes them to **shadow** the central value — meaning a future framework upgrade in `Directory.Build.props` would silently not apply to those projects.  
> The next step strips them out so each project inherits cleanly.

```powershell
# 1b. Strip the PropertyGroup already covered by Directory.Build.props
Get-ChildItem src/Modules/Notifications -Filter *.csproj -Recurse | ForEach-Object {
    (Get-Content $_.FullName -Raw) `
        -replace '(?s)\s*<PropertyGroup>.*?</PropertyGroup>', '' `
        | Set-Content $_.FullName -NoNewline
}
```

Each `.csproj` is now minimal — properties are inherited from `Directory.Build.props`:

```xml
<Project Sdk="Microsoft.NET.Sdk">

</Project>
```

```powershell
# 1c. Register them in the solution
dotnet sln add src/Modules/Notifications/Modules.Notifications.Domain
dotnet sln add src/Modules/Notifications/Modules.Notifications.Application
dotnet sln add src/Modules/Notifications/Modules.Notifications.Infrastructure

# 1d. Remove the auto-generated placeholder file from each project
Remove-Item src/Modules/Notifications/*/Class1.cs
```

Resulting folder layout:

```
src/Modules/Notifications/
├── Modules.Notifications.Domain/
├── Modules.Notifications.Application/
└── Modules.Notifications.Infrastructure/
```

---

## Step 2 — Configure project references

Edit each `.csproj` to wire the dependency chain (Domain ← Application ← Infrastructure).

**`Modules.Notifications.Domain.csproj`** — only needs `SharedKernel`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <ProjectReference Include="../../../SharedKernel/SharedKernel.csproj" />
  </ItemGroup>
</Project>
```

**`Modules.Notifications.Application.csproj`** — needs cross-module `Application` abstractions and its own Domain:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <ProjectReference Include="../../../Application/Application.csproj" />
    <ProjectReference Include="../Modules.Notifications.Domain/Modules.Notifications.Domain.csproj" />
  </ItemGroup>
  <ItemGroup>
    <InternalsVisibleTo Include="Application.UnitTests" />
  </ItemGroup>
</Project>
```

**`Modules.Notifications.Infrastructure.csproj`** — needs shared `Infrastructure`, Application, and (optionally) a public Api contract project:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <ProjectReference Include="../../../Application/Application.csproj" />
    <ProjectReference Include="../../../Infrastructure/Infrastructure.csproj" />
    <ProjectReference Include="../Modules.Notifications.Application/Modules.Notifications.Application.csproj" />
  </ItemGroup>
  <ItemGroup>
    <InternalsVisibleTo Include="Application.IntegrationTests" />
    <InternalsVisibleTo Include="Api.FunctionalTests" />
  </ItemGroup>
</Project>
```

Also add a reference to the new Infrastructure project from `Web.Api/Web.Api.csproj`:

```xml
<ProjectReference Include="../Modules/Notifications/Modules.Notifications.Infrastructure/Modules.Notifications.Infrastructure.csproj" />
```

---

## Step 3 — Define the Domain layer

### 3.1 — Domain errors

```powershell
New-Item -Path "src/Modules/Notifications/Modules.Notifications.Domain/Notifications/NotificationErrors.cs" -ItemType File -Force
```

```csharp
// NotificationErrors.cs
using SharedKernel;

namespace Modules.Notifications.Domain.Notifications;

public static class NotificationErrors
{
    public static Error NotFound(Guid id) =>
        Error.NotFound("Notification.NotFound", $"Notification '{id}' was not found.");
}
```

### 3.2 — Repository interface

```powershell
New-Item -Path "src/Modules/Notifications/Modules.Notifications.Domain/Notifications/INotificationRepository.cs" -ItemType File -Force
```

```csharp
// INotificationRepository.cs
namespace Modules.Notifications.Domain.Notifications;

public interface INotificationRepository
{
    Task<Notification?> GetByIdAsync(Guid id, CancellationToken ct = default);
    void Insert(Notification notification);
}
```

### 3.3 — Domain event

```powershell
New-Item -Path "src/Modules/Notifications/Modules.Notifications.Domain/Notifications/NotificationCreatedDomainEvent.cs" -ItemType File -Force
```

```csharp
// NotificationCreatedDomainEvent.cs
using SharedKernel;

namespace Modules.Notifications.Domain.Notifications;

public sealed record NotificationCreatedDomainEvent(Guid NotificationId) : IDomainEvent;
```

### 3.4 — Aggregate root

```powershell
New-Item -Path "src/Modules/Notifications/Modules.Notifications.Domain/Notifications/Notification.cs" -ItemType File -Force
```

```csharp
// Notification.cs
using SharedKernel;

namespace Modules.Notifications.Domain.Notifications;

public sealed class Notification : Entity
{
    private Notification(Guid id, Guid userId, string message)
        : base(id)
    {
        UserId  = userId;
        Message = message;
    }

    private Notification() { }  // required by EF Core

    public Guid   UserId  { get; private set; }
    public string Message { get; private set; } = string.Empty;

    public static Notification Create(Guid userId, string message)
    {
        var notification = new Notification(Guid.NewGuid(), userId, message);

        notification.Raise(new NotificationCreatedDomainEvent(notification.Id));

        return notification;
    }
}
```

---

## Step 4 — Wire the DbContext and Schema

### 4.1 — Schema constant

```powershell
New-Item -Path "src/Modules/Notifications/Modules.Notifications.Infrastructure/Database/Schema.cs" -ItemType File -Force
```

```csharp
// Schema.cs
namespace Modules.Notifications.Infrastructure.Database;

internal static class Schema
{
    internal const string Notifications = "notifications";
}
```

### 4.2 — EF Core entity configuration

```powershell
New-Item -Path "src/Modules/Notifications/Modules.Notifications.Infrastructure/Database/Configurations/NotificationConfiguration.cs" -ItemType File -Force
```

```csharp
// NotificationConfiguration.cs
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Notifications.Domain.Notifications;

namespace Modules.Notifications.Infrastructure.Database.Configurations;

internal sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> builder)
    {
        builder.ToTable("notifications", Schema.Notifications);
        builder.HasKey(n => n.Id);
        builder.Property(n => n.UserId).IsRequired();
        builder.Property(n => n.Message).HasMaxLength(500).IsRequired();
    }
}
```

### 4.3 — DbContext

```powershell
New-Item -Path "src/Modules/Notifications/Modules.Notifications.Infrastructure/Database/NotificationsDbContext.cs" -ItemType File -Force
```

```csharp
// NotificationsDbContext.cs
using Infrastructure.Outbox;
using Microsoft.EntityFrameworkCore;
using Modules.Notifications.Domain.Notifications;
using SharedKernel;

namespace Modules.Notifications.Infrastructure.Database;

public sealed class NotificationsDbContext(DbContextOptions<NotificationsDbContext> options)
    : DbContext(options), IUnitOfWork
{
    public DbSet<Notification> Notifications { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema.Notifications);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(NotificationsDbContext).Assembly);
        modelBuilder.ApplyOutboxConfiguration(Schema.Notifications); // shared helper
    }
}
```

## Step 5 — Create Application use cases

### 5.1 — Command

```powershell
New-Item -Path "src/Modules/Notifications/Modules.Notifications.Application/Notifications/Create/CreateNotificationCommand.cs" -ItemType File -Force
```

```csharp
// CreateNotificationCommand.cs
using Application.Abstractions.Messaging;

namespace Modules.Notifications.Application.Notifications.Create;

public sealed record CreateNotificationCommand(Guid UserId, string Message)
    : ICommand<Guid>;
```

### 5.2 — Command handler

```powershell
New-Item -Path "src/Modules/Notifications/Modules.Notifications.Application/Notifications/Create/CreateNotificationCommandHandler.cs" -ItemType File -Force
```

```csharp
// CreateNotificationCommandHandler.cs
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Modules.Notifications.Domain.Notifications;
using SharedKernel;

namespace Modules.Notifications.Application.Notifications.Create;

internal sealed class CreateNotificationCommandHandler(
    INotificationRepository repository,
    IUnitOfWork unitOfWork) : ICommandHandler<CreateNotificationCommand, Guid>
{
    public async Task<Result<Guid>> HandleAsync(
        CreateNotificationCommand command,
        CancellationToken cancellationToken)
    {
        var notification = Notification.Create(command.UserId, command.Message);

        repository.Insert(notification);

        await unitOfWork.SaveChangesAsync(cancellationToken);

        return notification.Id;
    }
}
```

### 5.3 — Query

```powershell
New-Item -Path "src/Modules/Notifications/Modules.Notifications.Application/Notifications/GetById/GetNotificationByIdQuery.cs" -ItemType File -Force
```

```csharp
// GetNotificationByIdQuery.cs
using Application.Abstractions.Messaging;

namespace Modules.Notifications.Application.Notifications.GetById;

public sealed record GetNotificationByIdQuery(Guid NotificationId)
    : IQuery<NotificationResponse>;

public sealed record NotificationResponse(Guid Id, Guid UserId, string Message);
```

### 5.4 — Query handler

```powershell
New-Item -Path "src/Modules/Notifications/Modules.Notifications.Application/Notifications/GetById/GetNotificationByIdQueryHandler.cs" -ItemType File -Force
```

```csharp
// GetNotificationByIdQueryHandler.cs
using Application.Abstractions.Messaging;
using Modules.Notifications.Domain.Notifications;
using SharedKernel;

namespace Modules.Notifications.Application.Notifications.GetById;

internal sealed class GetNotificationByIdQueryHandler(
    INotificationRepository repository) : IQueryHandler<GetNotificationByIdQuery, NotificationResponse>
{
    public async Task<Result<NotificationResponse>> HandleAsync(
        GetNotificationByIdQuery query,
        CancellationToken cancellationToken)
    {
        Notification? notification = await repository.GetByIdAsync(query.NotificationId, cancellationToken);

        if (notification is null)
        {
            return Result.Failure<NotificationResponse>(NotificationErrors.NotFound(query.NotificationId));
        }

        return new NotificationResponse(notification.Id, notification.UserId, notification.Message);
    }
}
```

---

## Step 6 — Add FluentValidation validators

Place the validator in the same folder as the command. `AddValidatorsFromAssembly()` picks it up automatically.

```powershell
New-Item -Path "src/Modules/Notifications/Modules.Notifications.Application/Notifications/Create/CreateNotificationCommandValidator.cs" -ItemType File -Force
```

```csharp
// CreateNotificationCommandValidator.cs
using FluentValidation;

namespace Modules.Notifications.Application.Notifications.Create;

internal sealed class CreateNotificationCommandValidator
    : AbstractValidator<CreateNotificationCommand>
{
    public CreateNotificationCommandValidator()
    {
        RuleFor(c => c.UserId).NotEmpty();

        RuleFor(c => c.Message)
            .NotEmpty()
            .MaximumLength(500);
    }
}
```

---

## Step 7 — Register handlers with Scrutor (Application DI)

```powershell
New-Item -Path "src/Modules/Notifications/Modules.Notifications.Application/DependencyInjection.cs" -ItemType File -Force
```

```csharp
// DependencyInjection.cs
using Application.Abstractions.Events;
using Application.Abstractions.Messaging;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;

namespace Modules.Notifications.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddNotificationsApplication(
        this IServiceCollection services)
    {
        services.Scan(scan => scan
            .FromAssemblies(typeof(DependencyInjection).Assembly)
            .AddClasses(c => c.AssignableTo(typeof(ICommandHandler<>)),    publicOnly: false)
                .AsImplementedInterfaces().WithTransientLifetime()
            .AddClasses(c => c.AssignableTo(typeof(ICommandHandler<,>)),   publicOnly: false)
                .AsImplementedInterfaces().WithTransientLifetime()
            .AddClasses(c => c.AssignableTo(typeof(IQueryHandler<,>)),     publicOnly: false)
                .AsImplementedInterfaces().WithTransientLifetime()
            .AddClasses(c => c.AssignableTo(typeof(IDomainEventHandler<>)), publicOnly: false)
                .AsImplementedInterfaces().WithTransientLifetime());

        services.AddValidatorsFromAssembly(
            typeof(DependencyInjection).Assembly,
            includeInternalTypes: true);

        return services;
    }
}
```

---

## Step 8 — Register Infrastructure services

```powershell
New-Item -Path "src/Modules/Notifications/Modules.Notifications.Infrastructure/DependencyInjection.cs" -ItemType File -Force
```

```csharp
// DependencyInjection.cs
using Infrastructure.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Notifications.Domain.Notifications;
using Modules.Notifications.Infrastructure.Database;
using Modules.Notifications.Infrastructure.Outbox;
using Modules.Notifications.Infrastructure.Repositories;
using SharedKernel;

namespace Modules.Notifications.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddNotificationsInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.TryAddSingleton<InsertOutboxMessagesInterceptor>();

        string? connectionString = configuration.GetConnectionString("Database");
        Ensure.NotNullOrEmpty(connectionString);

        services.AddDbContext<NotificationsDbContext>((sp, options) => options
            .UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable(
                    HistoryRepository.DefaultTableName,
                    Schema.Notifications))
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(sp.GetRequiredService<InsertOutboxMessagesInterceptor>()));

        services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<NotificationsDbContext>());

        services.AddScoped<INotificationRepository, NotificationRepository>();

        services.AddScoped<IProcessOutboxMessagesJob, ProcessOutboxMessagesJob>();

        return services;
    }
}
```

---

## Step 9 — Expose API endpoints

### 9.1 — Endpoint class

```powershell
New-Item -Path "src/Web.Api/Endpoints/Notifications/Create.cs" -ItemType File -Force
```

```csharp
// Create.cs
using Application.Abstractions.Messaging;
using Modules.Notifications.Application.Notifications.Create;
using SharedKernel;
using Web.Api.Extensions;
using Web.Api.Infrastructure;

namespace Web.Api.Endpoints.Notifications;

public sealed class Create : IEndpoint
{
    private sealed record Request(Guid UserId, string Message);

    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("notifications", async (
            Request request,
            IDispatcher dispatcher,
            CancellationToken cancellationToken) =>
        {
            var command = new CreateNotificationCommand(request.UserId, request.Message);

            Result<Guid> result = await dispatcher
                .SendAsync<CreateNotificationCommand, Guid>(command, cancellationToken);

            return result.Match(Results.Ok, CustomResults.Problem);
        })
        .WithTags(Tags.Notifications);
    }
}
```

### 9.2 — Add the tag constant to `Tags.cs`

Open `src/Web.Api/Endpoints/Tags.cs` and add one line:

```csharp
public const string Notifications = "Notifications";
```

---

## Step 10 — Wire everything into `Program.cs`

Add the two new calls **before** `AddApplication()` so that Scrutor's `Decorate()` can wrap the newly registered handlers.

```csharp
// src/Web.Api/Program.cs
builder.Services
    .AddUsersApplication()
    .AddTrainingApplication()
    .AddNotificationsApplication()          
    .AddApplication()                       // decorators applied AFTER all handler scans
    .AddUsersInfrastructure(builder.Configuration)
    .AddTrainingInfrastructure(builder.Configuration)
    .AddNotificationsInfrastructure(builder.Configuration)  
    .AddInfrastructure(builder.Configuration);
```

> **Why order matters:** `AddApplication()` calls Scrutor's `Decorate()` which wraps handlers that are **already** in the DI container. If you call `AddNotificationsApplication()` after `AddApplication()`, your handlers won't be decorated.

### 10.1 — Scaffold the EF migration

Now that DI is fully wired, `dotnet ef` can boot `Web.Api` and resolve `NotificationsDbContext`. Run the migration from the **solution root**:

```powershell
dotnet ef migrations add InitialCreate `
    --project src/Modules/Notifications/Modules.Notifications.Infrastructure `
    --startup-project src/Web.Api `
    --context NotificationsDbContext
```

```PMC
Add-Migration InitialCreate -Project Modules.Notifications.Infrastructure -StartupProject Web.Api -Context NotificationsDbContext
```

> **Why `--context` is required:** `Web.Api` references multiple modules, each with its own `DbContext`. Without `--context NotificationsDbContext`, EF tools cannot determine which one to target and will error.

---

## Bonus — Enforce boundaries with Architecture Tests

The `ArchitectureTests` project uses **NetArchTest** to guarantee no module references another module directly. After adding your module, verify the existing rules still pass:

```powershell
dotnet test tests/ArchitectureTests
```

If you add cross-module communication (e.g., Notifications reacts to a `UserCreatedDomainEvent` from Users), do it via **Integration Events** through `IEventBus` — never by directly referencing `Modules.Users.*` from `Modules.Notifications.*`.

---

## Quick Reference Checklist

```
☐ Step 1  — dotnet new classlib × 3 + dotnet sln add × 3
☐ Step 2  — Add ProjectReference entries in each .csproj
☐ Step 3  — New-Item × 4  (Errors, IRepository, DomainEvent, Aggregate)
☐ Step 4  — New-Item × 3  (Schema, EF config, DbContext)  ⚠ do NOT run migration yet
☐ Step 5  — New-Item × 4  (Command, CommandHandler, Query, QueryHandler)
☐ Step 6  — New-Item × 1  (Validator)
☐ Step 7  — New-Item × 1  (Application DependencyInjection.cs)
☐ Step 8  — New-Item × 1  (Infrastructure DependencyInjection.cs)
☐ Step 9  — New-Item × 1  (IEndpoint class) + Tags.cs edit
☐ Step 10 — Program.cs: insert 2 lines before AddApplication()
☐ Step 10.1 — dotnet ef migrations add --context <ModuleDbContext>  ← migration runs HERE
☐ Bonus   — dotnet test ArchitectureTests
```
