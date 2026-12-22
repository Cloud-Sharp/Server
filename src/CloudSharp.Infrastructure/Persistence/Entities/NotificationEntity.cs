namespace CloudSharp.Infrastructure.Persistence.Entities;

/// <summary>수신자별 영속 알림. 외부로는 PublicId와 허용된 스냅샷만 전달한다.</summary>
public sealed class NotificationEntity
{
    public long Id { get; set; }
    public Guid PublicId { get; set; }
    public long RecipientUserId { get; set; }
    public Guid SourceEventId { get; set; }
    public string Type { get; set; } = null!;
    public int PayloadVersion { get; set; }
    public string PayloadJson { get; set; } = null!;
    public long? ActorUserId { get; set; }
    public long? SpaceId { get; set; }
    public string? AggregateType { get; set; }
    public Guid? AggregatePublicId { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
}
