using Application.Abstractions.Messaging;

namespace Modules.Notifications.Application.Notifications.GetById;

public sealed record GetNotificationByIdQuery(Guid NotificationId)
    : IQuery<NotificationResponse>;

public sealed record NotificationResponse(Guid Id, Guid UserId, string Message);