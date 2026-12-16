namespace CloudSharp.Core.Messaging;

/// <summary>공용 Stream의 공개 계약. 내부 숫자 ID나 도메인 객체는 포함하지 않는다.</summary>
public sealed record StreamEvent(
    Guid EventId,
    string EventType,
    int EventVersion,
    DateTimeOffset OccurredAt,
    string? AggregateType,
    Guid? AggregatePublicId,
    EventHeaders Headers,
    EventPayload Payload);

public sealed record EventHeaders(string? CorrelationId = null);

public sealed record EventPayload(
    long? AggregateVersion = null,
    Guid? SpacePublicId = null,
    Guid? MountPublicId = null,
    Guid? FilePublicId = null,
    Guid? AnalysisPublicId = null,
    string? AnalysisType = null,
    Guid? UploaderPublicId = null,
    Guid? RequesterPublicId = null,
    Guid? TargetTagPublicId = null,
    Guid? UserPublicId = null,
    Guid? PreviousOwnerPublicId = null,
    Guid? NewOwnerPublicId = null,
    Guid? InviterPublicId = null,
    string? ErrorCode = null,
    string? Reason = null,
    DateTimeOffset? ReleasedAt = null);

public sealed record ScheduledEvent(StreamEvent Message, DateTimeOffset AvailableAt);
