using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.UseCases.Mounts;
using FluentValidation;

namespace CloudSharp.Core.UseCases.FileAnalyses.Execution;

/// <summary>Worker가 전달받은 분석을 해당 Job으로 점유하고 실행한다. 분석 유형은 메시지에 담긴 값이다.</summary>
public sealed record ExecuteFileAnalysisCommand(Guid AnalysisPublicId, Guid JobId, FileAnalysisType AnalysisType);

internal sealed class ExecuteFileAnalysisCommandValidator : AbstractValidator<ExecuteFileAnalysisCommand>
{
    public ExecuteFileAnalysisCommandValidator()
    {
        RuleFor(command => command.AnalysisPublicId).RequireAnalysisPublicId();
        RuleFor(command => command.JobId)
            .Must(MountInputValidationRules.IsPublicId)
            .WithErrorCode(ErrorCodes.Content.InvalidReference)
            .WithMessage("Job ID must be an RFC-variant UUIDv7.");
        RuleFor(command => command.AnalysisType).IsInEnum().WithErrorCode(ErrorCodes.Job.SchemaUnsupported);
    }
}
