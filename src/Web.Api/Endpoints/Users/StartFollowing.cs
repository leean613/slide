using Application.Abstractions.Messaging;
using Modules.Users.Application.Followers.StartFollowing;
using SharedKernel;
using Web.Api.Extensions;
using Web.Api.Infrastructure;

namespace Web.Api.Endpoints.Users;

public class StartFollowing : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("users/{userId}/follow/{followedId}", async (
            Guid userId,
            Guid followedId,
            IDispatcher dispatcher,
            CancellationToken cancellationToken) =>
        {
            var command = new StartFollowingCommand(userId, followedId);

            Result result = await dispatcher.SendAsync(command, cancellationToken);

            return result.Match(Results.NoContent, CustomResults.Problem);
        })
        .WithTags(Tags.Users);
    }
}
