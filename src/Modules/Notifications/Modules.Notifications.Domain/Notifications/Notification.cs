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