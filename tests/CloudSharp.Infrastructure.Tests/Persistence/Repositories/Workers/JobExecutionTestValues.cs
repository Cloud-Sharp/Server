using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Domain.Workers;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Workers;

/// <summary>RP-58~63 계약 테스트가 공유하는 결정적 식별자와 기본 전달·행 값이다.</summary>
internal static class JobExecutionTestValues
{
    public const string TrashGroup = "trash";
    public const string NotificationGroup = "notification";
    public const string FileAnalysisGroup = "file-analysis";
    public const string TrashJobType = "TrashOperationRequested";
    public const int TrashJobVersion = 2;
    public const string TrashConsumer = "trash-w1";
    public const string TrashMessageId = "1797379200000-0";
    public const string TrashNextMessageId = "1797379260000-0";
    public const string NotificationConsumer = "notification-w1";
    public const string NotificationJobType = "FileScanFailed";
    public const int NotificationJobVersion = 1;
    public const string DefaultFailureCode = "JOB_PROCESSING_FAILED";
    public const string LegacyDeadLetterId = "1797379250000-0";
    public const string FirstDeadLetterId = "1797379300000-0";
    public const string SecondDeadLetterId = "1797379310000-0";

    public static readonly TimeSpan LeaseDuration = TimeSpan.FromSeconds(60);
    public static readonly DateTimeOffset BaseTime = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);

    /// <summary>비교 가능한 결정적 UUIDv7 식별자다.</summary>
    public static Guid PublicId(int ordinal) =>
        Guid.Parse($"00000000-0000-7000-8000-{ordinal:D12}");

    public static DateTimeOffset Microsecond(this DateTimeOffset value, int microseconds) =>
        value.AddTicks(10L * microseconds);

    public static JobExecutionKey TrashKey(Guid eventId) => new(eventId, TrashGroup);

    public static JobExecutionKey NotificationKey(Guid eventId) => new(eventId, NotificationGroup);

    public static JobDelivery TrashDelivery(
        JobExecutionKey key,
        string? sourceMessageId = null,
        string? consumerName = null,
        string? jobType = null,
        int? jobVersion = null) =>
        new(key, sourceMessageId ?? TrashMessageId, consumerName ?? TrashConsumer,
            jobType ?? TrashJobType, jobVersion ?? TrashJobVersion);

    public static JobDelivery NotificationDelivery(
        JobExecutionKey key,
        string? sourceMessageId = null,
        string? consumerName = null,
        string? jobType = null,
        int? jobVersion = null) =>
        new(key, sourceMessageId ?? TrashMessageId, consumerName ?? NotificationConsumer,
            jobType ?? NotificationJobType, jobVersion ?? NotificationJobVersion);

    public static JobClaim.Start Start(JobDelivery delivery, Guid jobId, TimeSpan? duration = null) =>
        new(delivery, jobId, duration ?? LeaseDuration);

    public static JobClaim.TakeOver TakeOver(
        JobDelivery delivery,
        Guid jobId,
        int expectedAttempt,
        DateTimeOffset expectedLeaseExpiresAt,
        TimeSpan? duration = null) =>
        new(delivery, jobId, expectedAttempt, expectedLeaseExpiresAt, duration ?? LeaseDuration);

    public static JobLease Lease(Guid jobId, int attempt, TimeSpan? duration = null) =>
        new(jobId, attempt, duration ?? LeaseDuration);

    public static JobCompletion.Succeeded Succeeded(JobLease lease, string? resultJson = null) =>
        new(lease, resultJson);

    public static JobCompletion.Failed Failed(JobLease lease, Guid failureId, string errorCode) =>
        new(lease, failureId, errorCode);

    public static JobDeadConfirmation Confirmation(
        Guid jobId, int attempt, Guid failureId, string dlqMessageId) =>
        new(jobId, attempt, failureId, dlqMessageId);
}

internal static class JobExecutionStatusLabels
{
    public const string Processing = "PROCESSING";
    public const string Succeeded = "SUCCEEDED";
    public const string Failed = "FAILED";
    public const string Dead = "DEAD";

    public static string FromDomain(JobExecutionStatus status) => status switch
    {
        JobExecutionStatus.Processing => Processing,
        JobExecutionStatus.Succeeded => Succeeded,
        JobExecutionStatus.Failed => Failed,
        JobExecutionStatus.Dead => Dead,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    public static JobExecutionStatus ToDomain(string label) => label switch
    {
        Processing => JobExecutionStatus.Processing,
        Succeeded => JobExecutionStatus.Succeeded,
        Failed => JobExecutionStatus.Failed,
        Dead => JobExecutionStatus.Dead,
        _ => throw new ArgumentOutOfRangeException(nameof(label), label, null),
    };
}

/// <summary>저장 행 하나를 그대로 담는다. 시드와 관찰 결과를 비교하는 기준이다.</summary>
internal sealed record JobExecutionRow(
    long Id,
    Guid JobId,
    Guid SourceEventId,
    string ConsumerGroup,
    string SourceStreamId,
    string JobType,
    int JobVersion,
    string Status,
    string ConsumerName,
    int Attempt,
    Guid? FailureId,
    string? DlqMessageId,
    string? ResultJson,
    string? LastErrorCode,
    DateTimeOffset StartedAt,
    DateTimeOffset HeartbeatAt,
    DateTimeOffset? LeaseExpiresAt,
    DateTimeOffset? CompletedAt);

/// <summary>
/// SQL로 시드할 행 값이다. 상태별 CHECK 제약과 Reconstitute 조건을 만족하도록 호출자가 시각과
/// 상태별 열을 정한다. 의도적으로 어기는 케이스만 직접 SQL을 쓰거나 어긋난 값을 넘긴다.
/// </summary>
internal sealed record JobExecutionSeed(
    Guid JobId,
    Guid SourceEventId,
    string ConsumerGroup,
    string SourceStreamId,
    string JobType,
    int JobVersion,
    string Status,
    string ConsumerName,
    int Attempt,
    Guid? FailureId,
    string? DlqMessageId,
    string? ResultJson,
    string? LastErrorCode,
    DateTimeOffset StartedAt,
    DateTimeOffset HeartbeatAt,
    DateTimeOffset? LeaseExpiresAt,
    DateTimeOffset? CompletedAt)
{
    public JobExecutionRow ToRow(long id) => new(
        id, JobId, SourceEventId, ConsumerGroup, SourceStreamId, JobType, JobVersion, Status, ConsumerName,
        Attempt, FailureId, DlqMessageId, ResultJson, LastErrorCode, StartedAt, HeartbeatAt, LeaseExpiresAt,
        CompletedAt);
}

/// <summary>상태별 유효한 시드 행을 만든다.</summary>
internal static class JobExecutionSeeds
{
    public static JobExecutionSeed Processing(
        JobExecutionKey key,
        Guid jobId,
        DateTimeOffset startedAt,
        DateTimeOffset heartbeatAt,
        DateTimeOffset leaseExpiresAt,
        int attempt = 1,
        string consumerName = JobExecutionTestValues.TrashConsumer,
        string sourceStreamId = JobExecutionTestValues.TrashMessageId,
        string jobType = JobExecutionTestValues.TrashJobType,
        int jobVersion = JobExecutionTestValues.TrashJobVersion) =>
        new(jobId, key.SourceEventId, key.ConsumerGroup, sourceStreamId, jobType, jobVersion,
            JobExecutionStatusLabels.Processing, consumerName, attempt, null, null, null, null,
            startedAt, heartbeatAt, leaseExpiresAt, null);

    public static JobExecutionSeed Succeeded(
        JobExecutionKey key,
        Guid jobId,
        DateTimeOffset startedAt,
        DateTimeOffset heartbeatAt,
        DateTimeOffset completedAt,
        string? resultJson = null,
        int attempt = 1,
        string consumerName = JobExecutionTestValues.TrashConsumer,
        string sourceStreamId = JobExecutionTestValues.TrashMessageId,
        string jobType = JobExecutionTestValues.TrashJobType,
        int jobVersion = JobExecutionTestValues.TrashJobVersion) =>
        new(jobId, key.SourceEventId, key.ConsumerGroup, sourceStreamId, jobType, jobVersion,
            JobExecutionStatusLabels.Succeeded, consumerName, attempt, null, null, resultJson, null,
            startedAt, heartbeatAt, null, completedAt);

    public static JobExecutionSeed Failed(
        JobExecutionKey key,
        Guid jobId,
        Guid failureId,
        DateTimeOffset startedAt,
        DateTimeOffset heartbeatAt,
        DateTimeOffset completedAt,
        string errorCode = JobExecutionTestValues.DefaultFailureCode,
        int attempt = 1,
        string consumerName = JobExecutionTestValues.TrashConsumer,
        string sourceStreamId = JobExecutionTestValues.TrashMessageId,
        string jobType = JobExecutionTestValues.TrashJobType,
        int jobVersion = JobExecutionTestValues.TrashJobVersion) =>
        new(jobId, key.SourceEventId, key.ConsumerGroup, sourceStreamId, jobType, jobVersion,
            JobExecutionStatusLabels.Failed, consumerName, attempt, failureId, null, null, errorCode,
            startedAt, heartbeatAt, null, completedAt);

    public static JobExecutionSeed Dead(
        JobExecutionKey key,
        Guid jobId,
        Guid failureId,
        string dlqMessageId,
        DateTimeOffset startedAt,
        DateTimeOffset heartbeatAt,
        DateTimeOffset completedAt,
        string errorCode = JobExecutionTestValues.DefaultFailureCode,
        int attempt = 1,
        string consumerName = JobExecutionTestValues.TrashConsumer,
        string sourceStreamId = JobExecutionTestValues.TrashMessageId,
        string jobType = JobExecutionTestValues.TrashJobType,
        int jobVersion = JobExecutionTestValues.TrashJobVersion) =>
        new(jobId, key.SourceEventId, key.ConsumerGroup, sourceStreamId, jobType, jobVersion,
            JobExecutionStatusLabels.Dead, consumerName, attempt, failureId, dlqMessageId, null, errorCode,
            startedAt, heartbeatAt, null, completedAt);
}
