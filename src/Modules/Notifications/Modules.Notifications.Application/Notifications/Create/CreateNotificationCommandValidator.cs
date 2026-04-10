using FluentValidation;

namespace Modules.Notifications.Application.Notifications.Create;

internal sealed class CreateNotificationCommandValidator
    : AbstractValidator<CreateNotificationCommand>
{
    public CreateNotificationCommandValidator()
    {
        RuleFor(c => c.UserId).NotEmpty();

        RuleFor(c => c.Message)
            .NotEmpty()
            .MaximumLength(500);
    }
}