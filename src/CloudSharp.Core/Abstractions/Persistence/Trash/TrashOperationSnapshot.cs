using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Core.UseCases.Trash;

namespace CloudSharp.Core.Abstractions.Persistence.Trash;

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
    public ContentLocation Location { get; init; }
    public Guid? RequesterPublicId { get; init; }
    public string? WorkerId { get; init; }
    public DateTimeOffset? LeaseExpiresAt { get; init; }
    public string? Cursor { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }

    public TrashOperationTarget ToDomainTarget()
    {
        ArgumentNullException.ThrowIfNull(Target);
        var targetType = Target.Type switch
        {
            ContentEntryType.Folder => TrashOperationTargetType.Folder,
            ContentEntryType.File => TrashOperationTargetType.File,
            _ => throw new ArgumentOutOfRangeException(nameof(Target), "Unsupported trash operation target type."),
        };
        return new TrashOperationTarget(TargetEntryId, targetType, Target.PublicId);
    }

    public TrashOperation ToDomain()
    {
        return TrashOperation.Reconstitute(
            Id, PublicId, SpaceId, MountId, RequestedByUserId, OperationType,
            ToDomainTarget(), Status,
            Cursor, ProcessedCount, Attempt, WorkerId, LeaseExpiresAt, LastErrorCode,
            CreatedAt, UpdatedAt, StartedAt, CompletedAt, Location, RequesterPublicId);
    }

    public static TrashOperationSnapshot FromDomain(TrashOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var targetType = operation.RootTarget.Type switch
        {
            TrashOperationTargetType.Folder => ContentEntryType.Folder,
            TrashOperationTargetType.File => ContentEntryType.File,
            _ => throw new ArgumentOutOfRangeException(nameof(operation), "Unsupported trash operation target type."),
        };
        return new TrashOperationSnapshot(
            operation.Id, operation.PublicId, operation.SpaceId, operation.MountId, operation.RequestedByUserId,
            operation.OperationType, operation.RootTarget.EntryId, new TrashTarget(targetType, operation.RootTarget.PublicId),
            operation.Status, operation.ProcessedCount, operation.Attempt, operation.LastErrorCode,
            operation.CreatedAt, operation.UpdatedAt)
        {
            Location = operation.Location,
            RequesterPublicId = operation.RequesterPublicId,
            WorkerId = operation.WorkerId,
            LeaseExpiresAt = operation.LeaseExpiresAt,
            Cursor = operation.Cursor,
            StartedAt = operation.StartedAt,
            CompletedAt = operation.CompletedAt,
        };
    }
}
