using System.Collections.Frozen;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases;
using CloudSharp.Core.UseCases.Notifications.Dtos;
using CloudSharp.Core.UseCases.Notifications.Projections;
using FluentResults;

namespace CloudSharp.Core.Workers.Handlers;

public sealed class NotificationJobHandler(
    string eventType, IUseCase<ProjectNotificationsCommand, ProjectNotificationsResultDto> projection) : IJobHandler
{
    private static readonly FrozenSet<int> Versions = new[] { 1 }.ToFrozenSet();

    public string ConsumerGroup => Consumers.Notification;
    public string EventType => eventType;
    public IReadOnlySet<int> SupportedVersions => Versions;
    public JobMode Mode => JobMode.Transactional;
    public int ContractVersion => 1;

    public async Task<Result<JobOutcome>> HandleAsync(
        JobContext context, StreamEvent message, CancellationToken cancellationToken = default)
    {
        var result = await projection.ExecuteAsync(new(message), cancellationToken);
        return result.IsSuccess
            ? Result.Ok<JobOutcome>(new JobOutcome.Succeeded())
            : Result.Fail<JobOutcome>(result.Errors);
    }
}
