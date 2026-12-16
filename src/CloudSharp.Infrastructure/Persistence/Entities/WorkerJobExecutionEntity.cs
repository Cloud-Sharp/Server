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
    public DateTimeOffset? CompletedAt { get; set; }
}
