using FluentResults;

namespace CloudSharp.Core.Abstractions.Messaging;

public enum TrashOperationEventKind
{
    TrashOperationRequested = 1,
    TreeTrashed,
    TreeRestored,
    TreePurged,
    TrashOperationFailed,
}

/// <summary>현재 유즈케이스 트랜잭션에서 작업 단위 Outbox 이벤트를 등록한다.</summary>
public interface ITrashOperationEventWriter
{
    Task<Result> AddAsync(
        TrashOperationEventKind kind, Guid operationPublicId, CancellationToken cancellationToken = default);
}
