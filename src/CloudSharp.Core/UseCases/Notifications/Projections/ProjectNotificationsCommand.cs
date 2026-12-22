using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Messaging;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Notifications.Projections;

public sealed record ProjectNotificationsCommand(StreamEvent Source);

internal sealed class ProjectNotificationsCommandValidator : AbstractValidator<ProjectNotificationsCommand>
{
    public ProjectNotificationsCommandValidator()
    {
        RuleFor(x => x.Source)
            .Must(source => source is not null && !string.IsNullOrWhiteSpace(source.EventType)
                && EventCatalog.Routes.TryGetValue(source.EventType, out var route)
                && route.Group == Consumers.Notification && EventCatalog.IsValid(source, route))
            .WithErrorCode(ErrorCodes.Job.SchemaUnsupported)
            .WithMessage("A valid notification source is required.");
    }
}
