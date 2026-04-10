using SharedKernel;

namespace Modules.Notifications.Domain.Notifications;

public static class NotificationErrors
{
    public static Error NotFound(Guid id) =>
        Error.NotFound("Notification.NotFound", $"Notification '{id}' was not found.");
}
