using System.Diagnostics.CodeAnalysis;
using CloudSharp.Core.Domain.Workers;

namespace CloudSharp.Infrastructure.Persistence.Entities;

public enum WorkerExecutionStatus
{
    Processing,
    Succeeded,
    Failed,
    Dead,
}

public sealed class WorkerJobExecutionEntity
{
    public WorkerJobExecutionEntity() { }

    [SetsRequiredMembers]
    private WorkerJobExecutionEntity(WorkerJobExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        Id = execution.Id;
        UpdateFrom(execution);
    }

    public long Id { get; set; }
    public Guid JobId { get; set; }
    public Guid SourceEventId { get; set; }
    public required string ConsumerGroup { get; set; }
    public required string SourceStreamId { get; set; }
    public required string JobType { get; set; }
    public int JobVersion { get; set; }
    public WorkerExecutionStatus Status { get; set; }
    public required string ConsumerName { get; set; }
    public int Attempt { get; set; }
    public Guid? FailureId { get; set; }
    public string? DlqMessageId { get; set; }
    public string? ResultJson { get; set; }
    public string? LastErrorCode { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset HeartbeatAt { get; set; }
    public DateTimeOffset? LeaseExpiresAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }

    public WorkerJobExecution ToDomain()
    {
        var delivery = new JobDelivery(new JobExecutionKey(SourceEventId, ConsumerGroup),
            SourceStreamId, ConsumerName, JobType, JobVersion);
        var status = Status switch
        {
            WorkerExecutionStatus.Processing => JobExecutionStatus.Processing,
            WorkerExecutionStatus.Succeeded => JobExecutionStatus.Succeeded,
            WorkerExecutionStatus.Failed => JobExecutionStatus.Failed,
            WorkerExecutionStatus.Dead => JobExecutionStatus.Dead,
            _ => throw new InvalidOperationException($"Unknown worker execution status: {Status}."),
        };

        return WorkerJobExecution.Reconstitute(Id, JobId, delivery, status, Attempt,
            StartedAt, HeartbeatAt, LeaseExpiresAt, CompletedAt, ResultJson, FailureId, LastErrorCode, DlqMessageId);
    }

    public static WorkerJobExecutionEntity FromDomain(WorkerJobExecution execution) => new(execution);

    [MemberNotNull(nameof(ConsumerGroup), nameof(SourceStreamId), nameof(JobType), nameof(ConsumerName))]
    public void UpdateFrom(WorkerJobExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);

        JobId = execution.JobId;
        SourceEventId = execution.Key.SourceEventId;
        ConsumerGroup = execution.Key.ConsumerGroup;
        SourceStreamId = execution.Delivery.SourceMessageId;
        JobType = execution.Delivery.JobType;
        JobVersion = execution.Delivery.JobVersion;
        Status = execution.Status switch
        {
            JobExecutionStatus.Processing => WorkerExecutionStatus.Processing,
            JobExecutionStatus.Succeeded => WorkerExecutionStatus.Succeeded,
            JobExecutionStatus.Failed => WorkerExecutionStatus.Failed,
            JobExecutionStatus.Dead => WorkerExecutionStatus.Dead,
            _ => throw new InvalidOperationException($"Unknown job execution status: {execution.Status}."),
        };
        ConsumerName = execution.Delivery.ConsumerName;
        Attempt = execution.Attempt;
        FailureId = execution.FailureId;
        DlqMessageId = execution.DlqMessageId;
        ResultJson = execution.ResultJson;
        LastErrorCode = execution.LastErrorCode;
        StartedAt = execution.StartedAt;
        HeartbeatAt = execution.HeartbeatAt;
        LeaseExpiresAt = execution.LeaseExpiresAt;
        CompletedAt = execution.CompletedAt;
    }
}
