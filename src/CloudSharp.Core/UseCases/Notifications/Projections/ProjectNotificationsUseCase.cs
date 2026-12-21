using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Notifications.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Notifications.Projections;

public sealed class ProjectNotificationsUseCase : IUseCase<ProjectNotificationsCommand, ProjectNotificationsResultDto>
{
    public Task<Result<ProjectNotificationsResultDto>> ExecuteAsync(
        ProjectNotificationsCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();

        var validation = new ProjectNotificationsCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<ProjectNotificationsResultDto>());
        }

        throw new NotImplementedException();
    }
}
