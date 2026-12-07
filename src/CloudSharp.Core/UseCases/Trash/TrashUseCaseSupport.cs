using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.UseCases.Trash.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Trash;

/// <summary>
/// 다른 Worker가 lease를 가져가 현재 처리자가 더 이상 작업을 바꿀 수 없다. 해당 트랜잭션은 롤백되며 처리 실패로
/// 기록하지 않는다.
/// </summary>
internal sealed class TrashLeaseLostError() : Error("The trash operation lease is no longer owned by this worker.");

internal static class TrashUseCaseSupport
{
    internal static readonly TrashLeaseLostError LeaseLost = new();

    internal static bool IsLeaseLost(IEnumerable<IError> errors) => errors.OfType<TrashLeaseLostError>().Any();

    /// <summary>다른 작업이 처리 중인 항목 상태다. 쓰기·새 작업을 막는다.</summary>
    internal static bool IsIntermediate(ContentLifecycleStatus status) =>
        status is ContentLifecycleStatus.Trashing or ContentLifecycleStatus.Restoring or ContentLifecycleStatus.Purging;

    internal static ContentError InvalidState() =>
        new(ErrorCodes.Trash.InvalidState, "The content is not in the state this trash operation requires.");

    internal static ContentError OperationConflict() =>
        new(ErrorCodes.Trash.OperationConflict, "Another trash operation is processing the target or an ancestor.");

    internal static ContentError RestoreNameConflict() =>
        new(ErrorCodes.Trash.RestoreNameConflict, "The restore destination already contains an entry with this name.");

    internal static bool HasCode(IError error, string code) =>
        error.Metadata.TryGetValue(CloudSharpError.ErrorCodeMetadataKey, out var value) && Equals(value, code);

    internal static bool HasCode(IEnumerable<IError> errors, string code) => errors.Any(error => HasCode(error, code));

    /// <summary>동시에 겹친 요청이나 보존 Worker·다른 처리자와의 경합으로 더 이상 진행할 수 없는 변경이다.</summary>
    internal static bool IsConcurrentChange(IError error) =>
        HasCode(error, ErrorCodes.Common.PreconditionFailed)
        || HasCode(error, ErrorCodes.Common.ResourceNotFound)
        || HasCode(error, ErrorCodes.Content.NameConflict)
        || HasCode(error, ErrorCodes.Trash.InvalidState)
        || HasCode(error, ErrorCodes.Trash.OperationConflict);

    internal static TrashOperationDto ToDto(TrashOperationSnapshot operation) =>
        new(
            operation.PublicId,
            operation.OperationType,
            operation.Status,
            operation.Target,
            operation.ProcessedCount,
            operation.LastErrorCode,
            operation.CreatedAt,
            operation.UpdatedAt);

    internal static AdminTrashOperationDto ToAdminDto(FailedTrashOperationReadItem item) =>
        new(
            item.Operation.PublicId,
            item.SpacePublicId,
            item.MountPublicId,
            item.Operation.OperationType,
            item.Operation.Target,
            item.Operation.Attempt,
            item.Operation.LastErrorCode,
            item.Operation.CreatedAt,
            item.Operation.UpdatedAt);

    /// <summary>
    /// 루트 쓰기·저장 실패를 요청 오류로 바꾼다. 버전 충돌은 겹친 요청이었다는 뜻이고, 복원의 이름 유일성 위반은
    /// <c>TRASH_RESTORE_NAME_CONFLICT</c>다. 그 밖의 오류는 그대로 전달한다.
    /// </summary>
    internal static Result TranslateRootWriteFailure(IEnumerable<IError> errors, bool isRestore)
    {
        var materialized = errors.ToArray();
        if (materialized.Any(error => HasCode(error, ErrorCodes.Common.PreconditionFailed)))
        {
            return Result.Fail(OperationConflict());
        }

        if (isRestore && materialized.Any(error => HasCode(error, ErrorCodes.Content.NameConflict)))
        {
            return Result.Fail(RestoreNameConflict());
        }

        return Result.Fail(materialized);
    }

    internal static Result<T> TranslateRootWriteFailure<T>(IEnumerable<IError> errors, bool isRestore) =>
        Result.Fail<T>(TranslateRootWriteFailure(errors, isRestore).Errors);
}
