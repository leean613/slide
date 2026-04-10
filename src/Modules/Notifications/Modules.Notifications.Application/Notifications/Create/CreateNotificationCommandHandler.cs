using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Modules.Notifications.Application.Abstractions.Data;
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
