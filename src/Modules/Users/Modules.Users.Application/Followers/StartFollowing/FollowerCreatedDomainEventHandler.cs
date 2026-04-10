using Application.Abstractions.Events;
using Application.Abstractions.Messaging;
using Application.Abstractions.Notifications;
using Modules.Users.Application.Users;
using Modules.Users.Application.Users.GetById;
using Modules.Users.Domain.Followers;
using SharedKernel;

namespace Modules.Users.Application.Followers.StartFollowing;

internal sealed class FollowerCreatedDomainEventHandler(
    IDispatcher dispatcher,
    INotificationService notificationService) : IDomainEventHandler<FollowerCreatedDomainEvent>
{
    public async Task HandleAsync(FollowerCreatedDomainEvent domainEvent, CancellationToken cancellationToken = default)
    {
        Result<UserResponse> result = await dispatcher.QueryAsync<GetUserByIdQuery, UserResponse>(
            new GetUserByIdQuery(domainEvent.UserId),
            cancellationToken);

        if (result.IsFailure)
        {
            throw new UserNotFoundException(domainEvent.UserId);
        }

        await notificationService.SendAsync(
            domainEvent.FollowedId,
            $"{result.Value.Name} started following you!",
            cancellationToken);
    }
}
