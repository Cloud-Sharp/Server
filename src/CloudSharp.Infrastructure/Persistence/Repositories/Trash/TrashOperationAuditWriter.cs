using System.Text.Json;
using System.Text.Json.Serialization;
using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using FluentResults;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Trash;

/// <summary>감사 행을 등록만 한다. 업무 변경과 함께 UnitOfWork가 저장하므로 함께 커밋되거나 롤백된다.</summary>
internal sealed class TrashOperationAuditWriter(AppDbContext db) : ITrashOperationAuditWriter
{
    private const string RequestedEventType = "TRASH_OPERATION_REQUESTED";
    private const string RestartedEventType = "TRASH_OPERATION_RESTARTED";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public async Task<Result> RecordRequestAsync(
        TrashOperationSnapshot operation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (operation.OperationType is not (TrashOperationType.Trash or TrashOperationType.Purge))
            throw new ArgumentException("Only trash and purge requests are audited.", nameof(operation));

        return await RecordAsync(
            RequestedEventType, operation, operation.RequestedByUserId, operation.CreatedAt, reason: null,
            cancellationToken);
    }

    public async Task<Result> RecordRestartAsync(
        TrashOperationSnapshot operation, long adminUserId, string reason,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        return await RecordAsync(
            RestartedEventType, operation, adminUserId, operation.UpdatedAt, reason, cancellationToken);
    }

    private async Task<Result> RecordAsync(
        string eventType, TrashOperationSnapshot operation, long? actorUserId, DateTimeOffset occurredAt, string? reason,
        CancellationToken cancellationToken)
    {
        db.RequireTransaction(cancellationToken);

        // 새 작업의 snapshot에는 요청자 PublicId가, TR-07의 snapshot에는 Location도 없다. 바뀌지 않는 값이라 늘 함께 읽는다.
        var read = await db.ExecuteReadAsync((context, ct) => (
            from mount in context.Mounts
            join space in context.Spaces on mount.SpaceId equals space.Id
            where mount.Id == operation.MountId && space.Id == operation.SpaceId
            select new
            {
                SpacePublicId = space.PublicId,
                MountPublicId = mount.PublicId,
                ActorPublicId = context.Users.Where(user => user.Id == actorUserId)
                    .Select(user => (Guid?)user.PublicId).SingleOrDefault(),
            }).SingleAsync(ct), cancellationToken);
        if (read.IsFailed) return Result.Fail(read.Errors);

        var identifiers = read.Value;
        if (actorUserId is not null && identifiers.ActorPublicId is null)
            throw new InvalidOperationException("The audit actor must exist.");

        db.AuditEvents.Add(new AuditEventEntity
        {
            EventId = Guid.CreateVersion7(),
            EventType = eventType,
            ActorType = actorUserId is null ? AuditActorType.System : AuditActorType.User,
            ActorUserId = actorUserId,
            ActorPublicId = identifiers.ActorPublicId,
            SubjectType = operation.Target.Type switch
            {
                ContentEntryType.File => "FILE",
                ContentEntryType.Folder => "FOLDER",
                _ => throw new ArgumentOutOfRangeException(nameof(operation), "Unsupported trash operation target type."),
            },
            SubjectPublicId = operation.Target.PublicId,
            SpaceId = operation.SpaceId,
            SpacePublicId = identifiers.SpacePublicId,
            Outcome = AuditOutcome.Success,
            MetadataJson = JsonSerializer.Serialize(
                new Metadata(
                    identifiers.MountPublicId, operation.PublicId,
                    operation.OperationType.ToString().ToUpperInvariant(), reason),
                JsonOptions),
            OccurredAt = occurredAt,
            CreatedAt = DateTimeOffset.UtcNow,
        });
        return Result.Ok();
    }

    /// <summary>감사에 남길 수 있는 필드의 허용 목록이다.</summary>
    private sealed record Metadata(Guid MountPublicId, Guid OperationPublicId, string OperationType, string? Reason);
}
