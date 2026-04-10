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