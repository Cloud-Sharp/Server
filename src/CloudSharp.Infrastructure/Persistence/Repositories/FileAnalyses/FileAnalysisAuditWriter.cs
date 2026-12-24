using System.Text.Json;
using System.Text.Json.Serialization;
using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Common.Actors;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.FileAnalyses;

/// <summary>
/// 감사 행을 등록만 한다. 업무 변경과 함께 UnitOfWork가 저장하므로 함께 커밋되거나 롤백된다. 필요한 식별자는 모두 호출자가
/// 이미 읽은 값이므로 다시 조회하지 않는다.
/// </summary>
internal sealed class FileAnalysisAuditWriter(AppDbContext db) : IFileAnalysisAuditWriter
{
    private const string RetryRequestedEventType = "FILE_ANALYSIS_RETRY_REQUESTED";
    private const string MalwareDetectedEventType = "FILE_MALWARE_DETECTED";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly PostgresEnumNameTranslator EnumNames = new();

    public Task<Result> RecordRetryAsync(
        FileAnalysisRetryAudit audit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(audit.Actor);
        db.RequireTransaction(cancellationToken);
        if (audit.Actor.ActorType != ActorType.Session)
            throw new ArgumentException("Only a session actor can request a manual retry.", nameof(audit));

        Add(
            RetryRequestedEventType, audit.FilePublicId, audit.SpaceId, audit.SpacePublicId, audit.OccurredAt, audit.Actor,
            new RetryMetadata(
                audit.MountPublicId, audit.PreviousAnalysisPublicId, audit.NewAnalysisPublicId,
                EnumNames.TranslateMemberName(audit.AnalysisType.ToString()), audit.Reason));
        return Task.FromResult(Result.Ok());
    }

    public Task<Result> RecordMalwareDetectionAsync(
        FileMalwareDetectionAudit audit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(audit);
        db.RequireTransaction(cancellationToken);

        Add(
            MalwareDetectedEventType, audit.FilePublicId, audit.SpaceId, audit.SpacePublicId, audit.OccurredAt, actor: null,
            new DetectionMetadata(audit.MountPublicId, audit.AnalysisPublicId));
        return Task.FromResult(Result.Ok());
    }

    private void Add<TMetadata>(
        string eventType, Guid filePublicId, long spaceId, Guid spacePublicId, DateTimeOffset occurredAt,
        CurrentActor? actor, TMetadata metadata) =>
        db.AuditEvents.Add(new AuditEventEntity
        {
            EventId = Guid.CreateVersion7(),
            EventType = eventType,
            ActorType = actor is null ? AuditActorType.System : AuditActorType.User,
            ActorUserId = actor?.UserId,
            ActorPublicId = actor?.UserPublicId,
            SubjectType = "FILE",
            SubjectPublicId = filePublicId,
            SpaceId = spaceId,
            SpacePublicId = spacePublicId,
            Outcome = AuditOutcome.Success,
            MetadataJson = JsonSerializer.Serialize(metadata, JsonOptions),
            OccurredAt = occurredAt,
            CreatedAt = DateTimeOffset.UtcNow,
        });

    /// <summary>수동 재시도 감사에 남길 수 있는 필드의 허용 목록이다.</summary>
    private sealed record RetryMetadata(
        Guid MountPublicId, Guid PreviousAnalysisPublicId, Guid NewAnalysisPublicId, string AnalysisType, string? Reason);

    /// <summary>악성 탐지 감사에 남길 수 있는 필드의 허용 목록이다. 탐지 이름 같은 검사기 출력은 담지 않는다.</summary>
    private sealed record DetectionMetadata(Guid MountPublicId, Guid AnalysisPublicId);
}
