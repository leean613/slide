# POST API Request Flow — Supplementary Notes

> **Related file:** `post-api-request-flow.md`  
> Deeper explanations for Step 9 (Outbox Interceptor) and Step 11–12 (ProcessAsync).

---

## Q1 — What can `outboxMessages` be? *(Step 9, line 341)*

`outboxMessages` is a `List<OutboxMessage>` built by the LINQ pipeline inside `InsertOutboxMessages(DbContext context)`.

### Case 1 — Non-empty list (normal case)

Triggered when at least one tracked `Entity` has pending domain events.

For the `POST /api/v1/users` flow, one user is created → one event → one item:

```
[
  OutboxMessage {
    Id            = Guid.NewGuid(),
    Type          = "UserCreatedDomainEvent",
    Content       = "{\"$type\":\"UserCreatedDomainEvent\",\"UserId\":\"xyz\"}",
    OccurredOnUtc = DateTime.UtcNow
  }
]
```

### Case 2 — Multiple items

When multiple aggregates are tracked in the same `SaveChangesAsync` call
(e.g. a batch command that creates several entities, each raising events).
The list will have **one entry per event per entity**.

### Case 3 — Empty list `[]`

When no tracked entities have domain events. Happens when:
- `SaveChangesAsync` is called with no `Entity`-derived aggregates.
- `ClearDomainEvents()` was already called before the interceptor ran.
- All tracked objects are non-`Entity` types (e.g. `OutboxMessage` itself).

### Summary Table

| Scenario | `outboxMessages` value |
|---|---|
| `User.Create()` called (1 user, 1 event) | `List` with **1** `OutboxMessage` |
| Multiple aggregates with events in one save | `List` with **N** `OutboxMessage` items |
| No entities with domain events | **Empty** `List<OutboxMessage>` (`[]`) |

> **Key guarantee:** Whatever the list contains, it is added to the same `ChangeTracker`
> and saved atomically in the **same DB transaction** as the entity (`User`) itself.

---

## Q2 — What does `ProcessAsync` actually do? *(Step 11–12, line 399)*

Hangfire wakes `ProcessAsync` every ~15 seconds **after** the HTTP response has already
been returned. It acts as a background mail-delivery worker for domain events.

### Precondition — outbox table state (before the job runs)

```
| id   | type                   | content                                           | occurred_on_utc     | processed_on_utc |
|------|------------------------|---------------------------------------------------|---------------------|------------------|
| abc1 | UserCreatedDomainEvent | {"$type":"UserCreatedDomainEvent","UserId":"xyz"} | 2026-04-13 00:01:00 | NULL             |
```

### Step-by-step walkthrough

#### 1. Fetch unprocessed rows

```csharp
IReadOnlyList<OutboxMessageResponse> outboxMessages =
    await GetOutboxMessagesAsync(connection, transaction);
// SELECT TOP 15 ... WHERE processed_on_utc IS NULL
// FOR UPDATE SKIP LOCKED  ← safe for multiple server instances
```

Returns the row `{ id: "abc1", content: "{...}" }`.

#### 2. Deserialize JSON → real C# object

```csharp
IDomainEvent domainEvent =
    JsonConvert.DeserializeObject<IDomainEvent>(outboxMessage.Content, ...);
```

Recreates the concrete type using the `$type` field embedded by `TypeNameHandling.All`:

```csharp
// result:
var domainEvent = new UserCreatedDomainEvent(UserId: Guid.Parse("xyz"));
```

#### 3. Dispatch to the handler

```csharp
await _dispatcher.DispatchAsync(domainEvent);
```

Resolves `IDomainEventHandler<UserCreatedDomainEvent>` from DI and calls it:

```csharp
// Example handler (conceptual)
public async Task Handle(UserCreatedDomainEvent e)
{
    await emailService.SendWelcomeEmailAsync(e.UserId);
    await eventBus.PublishAsync(new UserRegisteredIntegrationEvent(e.UserId));
}
```

#### 4. Mark the row as processed

```csharp
await UpdateOutboxMessageAsync(connection, transaction, outboxMessage, exception);
```

| Result | Written to DB |
|---|---|
| ✅ Handler succeeded | `processed_on_utc = NOW()` |
| ❌ Handler threw exception | `error = "exception message"`, row stays unprocessed → retried next poll |

`transaction.Commit()` saves all updates atomically.

### Outbox table state after `ProcessAsync`

```
| id   | type                   | processed_on_utc     | error |
|------|------------------------|----------------------|-------|
| abc1 | UserCreatedDomainEvent | 2026-04-13 00:01:15  | NULL  |
```

### End-to-end timeline

```
POST /api/v1/users
        │
        ▼
  [HTTP 200 OK] ← returned immediately, user insert + outbox row saved together

  (~15 seconds later)
        │
        ▼
  Hangfire wakes ProcessAsync
        ├─ deserializes UserCreatedDomainEvent
        ├─ sends welcome email
        ├─ notifies other modules via IEventBus
        └─ marks row processed_on_utc = NOW()
```

### Why this matters — at-least-once delivery

If the app crashes **between dispatching the event and marking it processed**,
the row still has `processed_on_utc = NULL`. Hangfire will **retry** it on the
next poll, guaranteeing the event is eventually handled — even across restarts.
