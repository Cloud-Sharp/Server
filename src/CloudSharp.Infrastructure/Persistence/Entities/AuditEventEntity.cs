namespace CloudSharp.Infrastructure.Persistence.Entities;

public enum AuditActorType
{
    User,
    Mcp,
    System,
    Anonymous,
}

public enum AuditOutcome
{
    Success,
    Failure,
    Denied,
}

/// <summary>추가만 하는 감사 기록이다. 원본이 지워져도 남도록 내부 ID와 PublicId를 외래 키 없이 복사해 둔다.</summary>
public sealed class AuditEventEntity
{
    public long Id { get; set; }
    public Guid EventId { get; set; }
    public Guid? SourceEventId { get; set; }
    public required string EventType { get; set; }
    public AuditActorType ActorType { get; set; }
    public long? ActorUserId { get; set; }
    public Guid? ActorPublicId { get; set; }
    public string? SubjectType { get; set; }
    public Guid? SubjectPublicId { get; set; }
    public long? SpaceId { get; set; }
    public Guid? SpacePublicId { get; set; }
    public string? RequestId { get; set; }
    public string? TraceId { get; set; }
    public string? IpAddressHash { get; set; }
    public string? UserAgentSummary { get; set; }
    public AuditOutcome Outcome { get; set; }
    public string? ReasonCode { get; set; }
    public required string MetadataJson { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
