using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.UseCases.Notifications.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Notifications.Projections;

public sealed class ProjectNotificationsUseCase : IUseCase<ProjectNotificationsCommand, ProjectNotificationsResultDto>
{
    private INotificationStore NotificationStore { get; }
    private IClock Clock { get; }

    public ProjectNotificationsUseCase(INotificationStore notificationStore, IClock clock)
    {
        NotificationStore = notificationStore;
        Clock = clock;
    }

    public async Task<Result<ProjectNotificationsResultDto>> ExecuteAsync(
        ProjectNotificationsCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();

        var validation = new ProjectNotificationsCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<ProjectNotificationsResultDto>();
        }

        var plan = NotificationProjection.Plan(command.Source);
        if (plan is null)
        {
            return Result.Ok(new ProjectNotificationsResultDto());
        }

        var staged = await NotificationStore.StageAsync(
            command.Source, plan, Clock.UtcNow, cancellationToken).ConfigureAwait(false);
        return staged.IsSuccess
            ? Result.Ok(new ProjectNotificationsResultDto())
            : Result.Fail<ProjectNotificationsResultDto>(staged.Errors);
    }
}
