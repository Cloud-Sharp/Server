using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.UseCases.Trash;

namespace CloudSharp.Core.Abstractions.Persistence;

/// <summary>작업의 독립적인 읽기·변경 snapshot이다. 작업을 등록하기 전 Id는 0이다.</summary>
public sealed record TrashOperationSnapshot(
    long Id,
    Guid PublicId,
    long SpaceId,
    long MountId,
    long? RequestedByUserId,
    TrashOperationType OperationType,
    long TargetEntryId,
    TrashTarget Target,
    TrashOperationStatus Status,
    long ProcessedCount,
    int Attempt,
    string? LastErrorCode,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public string? WorkerId { get; init; }
    public DateTimeOffset? LeaseExpiresAt { get; init; }
    public string? Cursor { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
}
