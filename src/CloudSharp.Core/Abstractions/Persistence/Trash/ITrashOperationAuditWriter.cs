using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.Trash;

/// <summary>현재 유즈케이스 트랜잭션에서 휴지통 감사 기록을 등록한다.</summary>
public interface ITrashOperationAuditWriter
{
    /// <summary>작업의 요청자가 null이면 시스템 행위다.</summary>
    Task<Result> RecordRequestAsync(
        TrashOperationSnapshot operation, CancellationToken cancellationToken = default);

    Task<Result> RecordRestartAsync(
        TrashOperationSnapshot operation, long adminUserId, string reason,
        CancellationToken cancellationToken = default);
}
