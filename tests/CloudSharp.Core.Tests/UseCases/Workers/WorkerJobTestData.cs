using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Workers;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases.Workers;
using CloudSharp.Core.UseCases.Workers.Executions;
using FluentResults;

namespace CloudSharp.Core.Tests.UseCases.Workers;

internal static class WorkerJobTestData
{
    public static readonly DateTimeOffset Now = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);
    public static readonly TimeSpan Lease = TimeSpan.FromSeconds(60);
    public static readonly Guid V4Id = Guid.Parse("019b0000-0000-4000-8000-000000000999");

    public const string TrashGroup = "trash";
    public const string NotificationGroup = "notification";
    public const string FileAnalysisGroup = "file-analysis";
    public const string MalwareScanGroup = "malware-scan";
    public const string MetadataGroup = "metadata";
    public const string TrashConsumer = "trash-w1";
    public const string NotificationConsumer = "notification-w1";
    public const string DefaultMessageId = "1797379200000-0";
    public const string NewMessageId = "1797379200000-1";
    public const string OldMessageId = "1797379100000-0";
    public const string DlqMessageId = "1797379300000-0";
    public const string ExistingDlqMessageId = "1797379250000-0";
    public const string ResultJson = "{\"status\":\"COMPLETED\"}";
    public const string TrashEventType = "TrashOperationRequested";
    public const string NotificationEventType = "FileScanFailed";
    public const string AnalysisEventType = "FileAnalysisPlanned";

    public static readonly Guid EventId = PublicId(1);
    public static readonly Guid JobId = PublicId(2);
    public static readonly Guid FailureId = PublicId(3);
    public static readonly Guid OtherJobId = PublicId(4);
    public static readonly Guid OtherFailureId = PublicId(5);

    public static Guid PublicId(int sequence) =>
        Guid.Parse($"019b0000-0000-7000-8000-{sequence:000000000000}");

    public static string[] AllGroups =>
        [NotificationGroup, TrashGroup, FileAnalysisGroup, MalwareScanGroup, MetadataGroup];

    public static WorkerJobSettings Settings() => new(new Dictionary<string, WorkerJobGroupSettings>
    {
        [NotificationGroup] = new(JobMode.Transactional, Lease),
        [TrashGroup] = new(JobMode.Leased, Lease),
        [FileAnalysisGroup] = new(JobMode.Leased, Lease),
        [MalwareScanGroup] = new(JobMode.Leased, Lease),
        [MetadataGroup] = new(JobMode.Leased, Lease),
    });

    public static StreamEvent TrashRequested(Guid? eventId = null, DateTimeOffset? occurredAt = null) => new(
        eventId ?? EventId, TrashEventType, 1, occurredAt ?? Now, "TrashOperation", PublicId(100),
        new EventHeaders(), new EventPayload());

    public static StreamEvent FileScanFailed(
        Guid? eventId = null, DateTimeOffset? occurredAt = null, int eventVersion = 1) => new(
        eventId ?? EventId, NotificationEventType, eventVersion, occurredAt ?? Now, "File", PublicId(200),
        new EventHeaders(),
        new EventPayload(AggregateVersion: 1, SpacePublicId: PublicId(201), MountPublicId: PublicId(202)));

    public static StreamEvent FileCreated(Guid? eventId = null) => new(
        eventId ?? EventId, "FileCreated", 1, Now, "File", PublicId(203), new EventHeaders(),
        new EventPayload(AggregateVersion: 1, SpacePublicId: PublicId(201), MountPublicId: PublicId(202)));

    public static StreamEvent FolderRenamed(Guid? eventId = null, int eventVersion = 1) => new(
        eventId ?? EventId, "FolderRenamed", eventVersion, Now, "Folder", PublicId(300), new EventHeaders(),
        new EventPayload(AggregateVersion: 1, SpacePublicId: PublicId(301), MountPublicId: PublicId(302)));

    public static StreamEvent FileMalwareDetected(
        Guid? eventId = null, Guid? uploaderPublicId = null, int eventVersion = 1) => new(
        eventId ?? EventId, "FileMalwareDetected", eventVersion, Now, "File", PublicId(204), new EventHeaders(),
        new EventPayload(AggregateVersion: 1, SpacePublicId: PublicId(201), MountPublicId: PublicId(202),
            UploaderPublicId: uploaderPublicId ?? PublicId(500)));

    public static StreamEvent FileMalwareReleased(
        Guid? eventId = null, Guid? uploaderPublicId = null) => new(
        eventId ?? EventId, "FileMalwareReleased", 1, Now, "File", PublicId(205), new EventHeaders(),
        new EventPayload(AggregateVersion: 1, SpacePublicId: PublicId(201), MountPublicId: PublicId(202),
            UploaderPublicId: uploaderPublicId ?? PublicId(501), ReleasedAt: Now));

    public static StreamEvent TreePurged(Guid? eventId = null, Guid? requesterPublicId = null) => new(
        eventId ?? EventId, "TreePurged", 1, Now, "TrashOperation", PublicId(101), new EventHeaders(),
        new EventPayload(SpacePublicId: PublicId(301), MountPublicId: PublicId(302),
            RequesterPublicId: requesterPublicId));

    public static StreamEvent TrashOperationFailed(
        string errorCode, Guid? eventId = null, Guid? requesterPublicId = null) => new(
        eventId ?? EventId, "TrashOperationFailed", 1, Now, "TrashOperation", PublicId(102), new EventHeaders(),
        new EventPayload(SpacePublicId: PublicId(301), MountPublicId: PublicId(302),
            RequesterPublicId: requesterPublicId, ErrorCode: errorCode));

    public static StreamEvent SpaceDeletionStarted(Guid? eventId = null) => new(
        eventId ?? EventId, "SpaceDeletionStarted", 1, Now, "Space", PublicId(600), new EventHeaders(),
        new EventPayload(AggregateVersion: 1));

    public static StreamEvent SpaceOwnershipTransferred(
        Guid previousOwnerPublicId, Guid newOwnerPublicId, Guid? eventId = null) => new(
        eventId ?? EventId, "SpaceOwnershipTransferred", 1, Now, "Space", PublicId(601), new EventHeaders(),
        new EventPayload(AggregateVersion: 1, PreviousOwnerPublicId: previousOwnerPublicId,
            NewOwnerPublicId: newOwnerPublicId));

    public static StreamEvent SpaceMemberRolesReplaced(Guid userPublicId, Guid? eventId = null) => new(
        eventId ?? EventId, "SpaceMemberRolesReplaced", 1, Now, "SpaceMembership", PublicId(602), new EventHeaders(),
        new EventPayload(AggregateVersion: 1, SpacePublicId: PublicId(603), UserPublicId: userPublicId));

    public static StreamEvent SpaceMemberSuspended(Guid userPublicId, Guid? eventId = null) => new(
        eventId ?? EventId, "SpaceMemberSuspended", 1, Now, "SpaceMembership", PublicId(604), new EventHeaders(),
        new EventPayload(AggregateVersion: 1, SpacePublicId: PublicId(603), UserPublicId: userPublicId));

    public static StreamEvent SpaceInviteAccepted(Guid inviterPublicId, Guid? eventId = null) => new(
        eventId ?? EventId, "SpaceInviteAccepted", 1, Now, "SpaceInvite", PublicId(605), new EventHeaders(),
        new EventPayload(AggregateVersion: 1, SpacePublicId: PublicId(606), InviterPublicId: inviterPublicId));

    public static StreamEvent FileAnalysisPlanned(
        Guid? eventId = null,
        string? analysisType = "MALWARE_SCAN",
        int eventVersion = 1,
        Guid? aggregatePublicId = null,
        DateTimeOffset? occurredAt = null)
    {
        var analysisId = aggregatePublicId ?? PublicId(400);
        return new StreamEvent(
            eventId ?? EventId, AnalysisEventType, eventVersion, occurredAt ?? Now, "FileAnalysis", analysisId,
            new EventHeaders(), new EventPayload(AnalysisPublicId: analysisId, AnalysisType: analysisType));
    }

    public static ExecuteWorkerJobCommand DefaultTrashCommand() => TrashCommand(
        EventId, TrashEventType, TrashRequested(EventId));

    public static ExecuteWorkerJobCommand TrashCommand(
        Guid? eventId,
        string? eventType,
        StreamEvent? message,
        string consumerGroup = TrashGroup,
        string consumerName = TrashConsumer,
        string sourceMessageId = DefaultMessageId) =>
        new(consumerGroup, consumerName, sourceMessageId, eventId, eventType, message);

    public static ExecuteWorkerJobCommand DefaultNotificationCommand() => NotificationCommand(
        EventId, NotificationEventType, FileScanFailed(EventId));

    public static ExecuteWorkerJobCommand NotificationCommand(
        Guid? eventId,
        string? eventType,
        StreamEvent? message,
        string consumerGroup = NotificationGroup,
        string consumerName = NotificationConsumer,
        string sourceMessageId = DefaultMessageId) =>
        new(consumerGroup, consumerName, sourceMessageId, eventId, eventType, message);

    public static JobDelivery Delivery(
        string consumerGroup = TrashGroup,
        string sourceMessageId = DefaultMessageId,
        string consumerName = TrashConsumer,
        string jobType = TrashEventType,
        int jobVersion = 2,
        Guid? eventId = null) =>
        new(new JobExecutionKey(eventId ?? EventId, consumerGroup), sourceMessageId, consumerName, jobType, jobVersion);

    public static JobDelivery NotificationDelivery(
        string sourceMessageId = DefaultMessageId,
        string consumerName = NotificationConsumer,
        int jobVersion = 2,
        Guid? eventId = null) =>
        Delivery(NotificationGroup, sourceMessageId, consumerName, NotificationEventType, jobVersion, eventId);

    public static WorkerJobExecution Processing(
        JobDelivery delivery,
        Guid? jobId = null,
        int attempt = 1,
        DateTimeOffset? startedAt = null,
        DateTimeOffset? heartbeatAt = null,
        DateTimeOffset? leaseExpiresAt = null,
        long id = 1)
    {
        var heartbeat = heartbeatAt ?? Now;
        var started = startedAt ?? heartbeat;
        var expires = leaseExpiresAt ?? heartbeat.Add(Lease);
        return WorkerJobExecution.Reconstitute(id, jobId ?? JobId, delivery, JobExecutionStatus.Processing, attempt,
            started, heartbeat, expires, null, null, null, null, null);
    }

    public static WorkerJobExecution Acquired(
        JobClaim claim, int? attempt = null, DateTimeOffset? heartbeatAt = null)
    {
        var heartbeat = heartbeatAt ?? Now;
        return claim switch
        {
            JobClaim.Start start => Processing(
                start.Delivery, start.JobId, attempt ?? 1, heartbeat, heartbeat, heartbeat.Add(start.Duration)),
            JobClaim.TakeOver takeOver => Processing(
                takeOver.Delivery, takeOver.JobId, attempt ?? takeOver.ExpectedAttempt + 1,
                heartbeat, heartbeat, heartbeat.Add(takeOver.Duration)),
            _ => throw new InvalidOperationException("Unknown claim type."),
        };
    }

    public static WorkerJobExecution Succeeded(
        JobDelivery delivery,
        Guid? jobId = null,
        int attempt = 1,
        DateTimeOffset? completedAt = null,
        string? resultJson = null,
        long id = 1)
    {
        var completed = completedAt ?? Now;
        return WorkerJobExecution.Reconstitute(id, jobId ?? JobId, delivery, JobExecutionStatus.Succeeded, attempt,
            completed, completed, null, completed, resultJson, null, null, null);
    }

    public static WorkerJobExecution Failed(
        JobDelivery delivery,
        Guid? jobId = null,
        Guid? failureId = null,
        int attempt = 1,
        DateTimeOffset? completedAt = null,
        string errorCode = ErrorCodes.Common.ResourceNotFound,
        long id = 1)
    {
        var completed = completedAt ?? Now;
        return WorkerJobExecution.Reconstitute(id, jobId ?? JobId, delivery, JobExecutionStatus.Failed, attempt,
            completed, completed, null, completed, null, failureId ?? FailureId, errorCode, null);
    }

    public static WorkerJobExecution Dead(
        JobDelivery delivery,
        Guid? jobId = null,
        Guid? failureId = null,
        int attempt = 1,
        DateTimeOffset? completedAt = null,
        string errorCode = ErrorCodes.Common.ResourceNotFound,
        string dlqMessageId = ExistingDlqMessageId,
        long id = 1)
    {
        var completed = completedAt ?? Now;
        return WorkerJobExecution.Reconstitute(id, jobId ?? JobId, delivery, JobExecutionStatus.Dead, attempt,
            completed, completed, null, completed, null, failureId ?? FailureId, errorCode, dlqMessageId);
    }

    public static WorkerJobExecution SucceededFrom(
        JobCompletion completion, JobDelivery delivery, DateTimeOffset completedAt, Guid? jobId = null)
    {
        if (completion is not JobCompletion.Succeeded succeeded)
        {
            throw new InvalidOperationException("Expected a succeeded completion.");
        }

        return Succeeded(delivery, jobId ?? succeeded.Lease.JobId, succeeded.Lease.Attempt, completedAt,
            succeeded.ResultJson);
    }

    public static WorkerJobExecution FailedFrom(
        JobCompletion completion, JobDelivery delivery, DateTimeOffset completedAt, Guid? jobId = null)
    {
        if (completion is not JobCompletion.Failed failed)
        {
            throw new InvalidOperationException("Expected a failed completion.");
        }

        return Failed(delivery, jobId ?? failed.Lease.JobId, failed.FailureId, failed.Lease.Attempt,
            completedAt, failed.ErrorCode);
    }

    public static Result<JobExecutionRead> ReadResponse(WorkerJobExecution? execution, DateTimeOffset? observedAt) =>
        Result.Ok(new JobExecutionRead(
            execution is null ? null : Copy(execution), observedAt ?? Now));

    public static WorkerJobExecution Copy(WorkerJobExecution execution) => WorkerJobExecution.Reconstitute(
        execution.Id, execution.JobId, execution.Delivery, execution.Status, execution.Attempt,
        execution.StartedAt, execution.HeartbeatAt, execution.LeaseExpiresAt, execution.CompletedAt,
        execution.ResultJson, execution.FailureId, execution.LastErrorCode, execution.DlqMessageId);
}
