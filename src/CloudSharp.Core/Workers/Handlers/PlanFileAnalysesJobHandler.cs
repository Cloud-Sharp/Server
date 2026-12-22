using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using CloudSharp.Core.UseCases.FileAnalyses.Execution;
using CloudSharp.Core.UseCases.FileAnalyses.Planning;
using FluentResults;

namespace CloudSharp.Core.Workers.Handlers;

/// <summary>FA-01을 호출한다. 파일이 없거나 이미 계획된 유형뿐이면 FA-01이 빈 결과로 성공한다.</summary>
public sealed class PlanFileAnalysesJobHandler(
    IUseCase<PlanFileAnalysesCommand, PlanFileAnalysesResultDto> planning)
    : LeasedJobHandler(Consumers.FileAnalysis, "FileCreated")
{
    public override async Task<Result<JobOutcome>> HandleAsync(
        JobContext context, StreamEvent message, CancellationToken cancellationToken = default)
    {
        var command = new PlanFileAnalysesCommand(message.AggregatePublicId!.Value);
        var result = await planning.ExecuteAsync(command, cancellationToken);
        if (result.IsFailed && IsContention(result.Errors))
        {
            // 다른 계획이나 파일 변경이 먼저 커밋됐다. 최신 이력으로 다시 부르면 이미 계획된 유형은 건너뛴다.
            result = await planning.ExecuteAsync(command, cancellationToken);
        }

        return result.IsSuccess
            ? Result.Ok<JobOutcome>(new JobOutcome.Succeeded())
            : Result.Fail<JobOutcome>(result.Errors);
    }

    private static bool IsContention(IReadOnlyList<IError> errors) =>
        FileAnalysisExecutionPolicy.HasCode(errors, ErrorCodes.Common.PreconditionFailed)
        || FileAnalysisExecutionPolicy.HasCode(errors, ErrorCodes.FileAnalysis.InvalidState);
}
