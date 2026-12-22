using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using CloudSharp.Core.UseCases.FileAnalyses.Execution;
using FluentResults;

namespace CloudSharp.Core.Workers.Handlers;

/// <summary>
/// 배정받은 그룹에서 FA-02를 호출한다. 회차가 바뀌어도 JobId가 같으므로 인계한 쪽이 같은 실행을 이어서 처리한다.
/// </summary>
public sealed class ExecuteFileAnalysisJobHandler(
    string consumerGroup, IUseCase<ExecuteFileAnalysisCommand, ExecuteFileAnalysisResultDto> execution)
    : LeasedJobHandler(consumerGroup, "FileAnalysisPlanned")
{
    public override async Task<Result<JobOutcome>> HandleAsync(
        JobContext context, StreamEvent message, CancellationToken cancellationToken = default)
    {
        if (EventCatalog.ParseAnalysisType(message.Payload.AnalysisType) is not { } analysisType)
        {
            return Result.Fail<JobOutcome>(
                new JobError(ErrorCodes.Job.SchemaUnsupported, "The analysis type is not supported."));
        }

        var result = await execution.ExecuteAsync(
            new(message.Payload.AnalysisPublicId!.Value, context.JobId, analysisType), cancellationToken);
        return result.IsSuccess
            ? Result.Ok<JobOutcome>(new JobOutcome.Succeeded(Notice: Notice(result.Value)))
            : Result.Fail<JobOutcome>(result.Errors);
    }

    // 이번 호출이 실행을 FAILED로 끝냈을 때만 원인이 있다.
    private static JobNotice? Notice(ExecuteFileAnalysisResultDto execution) => execution switch
    {
        { OriginalErrorCode: null or ErrorCodes.FileAnalysis.TargetUnavailable or ErrorCodes.FileAnalysis.ScanDisabled } => null,
        { RetryScheduled: true } => new(JobNoticeLevel.Warning, execution.OriginalErrorCode),
        { OriginalErrorCode: ErrorCodes.FileAnalysis.ProviderFailed or ErrorCodes.FileAnalysis.Timeout } =>
            new(JobNoticeLevel.Error, ErrorCodes.FileAnalysis.RetryExhausted, execution.OriginalErrorCode),
        { OriginalErrorCode: ErrorCodes.FileAnalysis.Unsupported } =>
            new(JobNoticeLevel.Information, execution.OriginalErrorCode),
        _ => new(JobNoticeLevel.Error, execution.OriginalErrorCode),
    };
}
