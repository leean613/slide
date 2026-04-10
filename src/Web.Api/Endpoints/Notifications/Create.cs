using Application.Abstractions.Messaging;
using Modules.Notifications.Application.Notifications.Create;
using SharedKernel;
using Web.Api.Extensions;
using Web.Api.Infrastructure;

namespace Web.Api.Endpoints.Notifications;

public sealed class Create : IEndpoint
{
    private sealed record CreateNotificationRequest(Guid UserId, string Message);

    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("notifications", async (
            CreateNotificationRequest request,
            IDispatcher dispatcher,
            CancellationToken cancellationToken) =>
        {
            var command = new CreateNotificationCommand(request.UserId, request.Message);

            Result<Guid> result = await dispatcher
                .SendAsync<CreateNotificationCommand, Guid>(command, cancellationToken);

            return result.Match(Results.Ok, CustomResults.Problem);
        })
        .WithTags(Tags.Notifications);
    }
}
