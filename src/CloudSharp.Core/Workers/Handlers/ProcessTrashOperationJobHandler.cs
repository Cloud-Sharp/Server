using System.Text.Json;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases;
using CloudSharp.Core.UseCases.Trash.Dtos;
using CloudSharp.Core.UseCases.Trash.Processing;
using FluentResults;

namespace CloudSharp.Core.Workers.Handlers;

/// <summary>
/// TR-06을 호출한다. TR-06이 업무 실패를 저장했으면 Job은 성공이고 재시도 여부는 TR-08이 정한다.
/// </summary>
public sealed class ProcessTrashOperationJobHandler(
    IUseCase<ProcessTrashOperationCommand, ProcessTrashOperationResultDto> processing)
    : LeasedJobHandler(Consumers.Trash, "TrashOperationRequested")
{
    public override async Task<Result<JobOutcome>> HandleAsync(
        JobContext context, StreamEvent message, CancellationToken cancellationToken = default)
    {
        // 같은 인스턴스가 인계해도 회차마다 점유자가 달라야 이전 회차의 저장을 거절할 수 있다.
        var result = await processing.ExecuteAsync(
            new(message.AggregatePublicId!.Value, context.LeaseOwner), cancellationToken);
        if (result.IsFailed)
        {
            return Result.Fail<JobOutcome>(result.Errors);
        }

        // 이전 도메인 점유가 남아 있거나 처리 중에 점유를 잃었다. 다음 전달이 이어받는다.
        return Result.Ok<JobOutcome>(result.Value.Status == TrashOperationStatus.Processing
            ? new JobOutcome.Deferred()
            : new JobOutcome.Succeeded(Summary(result.Value.Status), Notice(result.Value)));
    }

    private static string Summary(TrashOperationStatus status) =>
        JsonSerializer.Serialize(new { status = status.ToString().ToUpperInvariant() });

    private static JobNotice? Notice(ProcessTrashOperationResultDto operation) => operation switch
    {
        { FailureCode: null } => null,
        { LastErrorCode: ErrorCodes.Trash.RetryExhausted } =>
            new(JobNoticeLevel.Error, ErrorCodes.Trash.RetryExhausted, operation.FailureCode),
        _ => new(JobNoticeLevel.Warning, operation.FailureCode),
    };
}
