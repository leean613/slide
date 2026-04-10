using SharedKernel;

namespace Modules.Notifications.Domain.Notifications;

public sealed record NotificationCreatedDomainEvent(Guid NotificationId) : IDomainEvent;