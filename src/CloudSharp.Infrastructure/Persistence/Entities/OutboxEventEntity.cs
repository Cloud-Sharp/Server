namespace CloudSharp.Infrastructure.Persistence.Entities;

public enum OutboxStatus
{
    Pending,
    Processing,
    Published,
    Dead,
}

public sealed class OutboxEventEntity
{
    public long Id { get; set; }
    public Guid EventId { get; set; }
    public required string EventType { get; set; }
    public int EventVersion { get; set; }
    public string? AggregateType { get; set; }
    public long? AggregateId { get; set; }
    public Guid? AggregatePublicId { get; set; }
    public long? SpaceId { get; set; }
    public long? ActorUserId { get; set; }
    public required string PayloadJson { get; set; }
    public required string HeadersJson { get; set; }
    public OutboxStatus Status { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset AvailableAt { get; set; }
    public string? LockedBy { get; set; }
    public DateTimeOffset? LockedUntil { get; set; }
    public string? StreamMessageId { get; set; }
    public string? LastErrorCode { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
}
