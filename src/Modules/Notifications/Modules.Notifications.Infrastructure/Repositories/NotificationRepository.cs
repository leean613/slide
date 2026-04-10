using Microsoft.EntityFrameworkCore;
using Modules.Notifications.Domain.Notifications;
using Modules.Notifications.Infrastructure.Database;

namespace Modules.Notifications.Infrastructure.Repositories;

internal sealed class NotificationRepository(NotificationsDbContext context) : INotificationRepository
{
    public Task<Notification?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        return context.Notifications.FirstOrDefaultAsync(n => n.Id == id, ct);
    }

    public void Insert(Notification notification)
    {
        context.Notifications.Add(notification);
    }
}
