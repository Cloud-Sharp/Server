using CloudSharp.Core.Domain.TrashOperations;

namespace CloudSharp.Core.UseCases.Trash.Dtos;

/// <summary>
/// 한 번의 처리를 마친 작업의 상태다. <see cref="FailureCode"/>는 이번 처리가 실패한 원래 원인이며 실패하지 않았으면 null이다.
/// <see cref="LastErrorCode"/>가 <c>TRASH_RETRY_EXHAUSTED</c>이면 Worker 호스트가 원래 원인과 함께 Error 로그와 지표로 남긴다.
/// </summary>
public sealed record ProcessTrashOperationResultDto(
    TrashOperationStatus Status,
    string? LastErrorCode,
    string? FailureCode);
