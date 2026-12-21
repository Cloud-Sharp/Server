using System.Text.Json;
using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.TrashOperations;

namespace CloudSharp.Infrastructure.Persistence.Entities;

public sealed class TrashOperationEntity
{
    public long Id { get; set; }
    public Guid PublicId { get; set; }
    public long SpaceId { get; set; }
    public long MountId { get; set; }
    public long? RequestedByUserId { get; set; }
    public TrashOperationType OperationType { get; set; }
    public ContentTargetType TargetType { get; set; }
    public long? FileId { get; set; }
    public long? FolderId { get; set; }
    public TrashOperationStatus Status { get; set; }
    public string? CursorJson { get; set; }
    public long? TotalCount { get; set; }
    public long ProcessedCount { get; set; }
    public int Attempt { get; set; }
    public string? WorkerId { get; set; }
    public DateTimeOffset? LeaseExpiresAt { get; set; }
    public string? LastErrorCode { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }

    public TrashOperation ToDomain(Guid targetPublicId, ContentLocation location, Guid? requesterPublicId)
    {
        var target = TargetType switch
        {
            ContentTargetType.File when FileId is { } id && FolderId is null =>
                new TrashOperationTarget(id, TrashOperationTargetType.File, targetPublicId),
            ContentTargetType.Folder when FolderId is { } id && FileId is null =>
                new TrashOperationTarget(id, TrashOperationTargetType.Folder, targetPublicId),
            _ => throw new InvalidOperationException("Invalid trash operation target.")
        };
        return TrashOperation.Reconstitute(Id, PublicId, SpaceId, MountId, RequestedByUserId, OperationType, target,
            Status, CursorJson is null ? null : JsonSerializer.Deserialize<string>(CursorJson),
            ProcessedCount, Attempt, WorkerId, LeaseExpiresAt, LastErrorCode, CreatedAt, UpdatedAt, StartedAt, CompletedAt,
            location, requesterPublicId);
    }

    public static TrashOperationEntity FromDomain(TrashOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var target = operation.RootTarget;
        var row = new TrashOperationEntity
        {
            Id = operation.Id,
            PublicId = operation.PublicId,
            SpaceId = operation.SpaceId,
            MountId = operation.MountId,
            RequestedByUserId = operation.RequestedByUserId,
            OperationType = operation.OperationType,
            CreatedAt = operation.CreatedAt,
            TargetType = target.Type == TrashOperationTargetType.File ? ContentTargetType.File : ContentTargetType.Folder,
            FileId = target.Type == TrashOperationTargetType.File ? target.EntryId : null,
            FolderId = target.Type == TrashOperationTargetType.Folder ? target.EntryId : null,
        };
        row.UpdateFrom(operation);
        return row;
    }

    public void UpdateFrom(TrashOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        Status = operation.Status;
        CursorJson = EncodeCursor(operation.Cursor);
        ProcessedCount = operation.ProcessedCount;
        Attempt = operation.Attempt;
        WorkerId = operation.WorkerId;
        LeaseExpiresAt = operation.LeaseExpiresAt;
        LastErrorCode = operation.LastErrorCode;
        UpdatedAt = operation.UpdatedAt;
        StartedAt = operation.StartedAt;
        CompletedAt = operation.CompletedAt;
    }

    // Cursor는 도메인에서 해석하지 않는 문자열이다. JSONB에서도 원문 그대로 왕복한다.
    internal static string? EncodeCursor(string? cursor) => cursor is null ? null : JsonSerializer.Serialize(cursor);
}
