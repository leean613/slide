using Application.Abstractions.Messaging;

namespace Modules.Notifications.Application.Notifications.Create;

public sealed record CreateNotificationCommand(Guid UserId, string Message)
    : ICommand<Guid>;