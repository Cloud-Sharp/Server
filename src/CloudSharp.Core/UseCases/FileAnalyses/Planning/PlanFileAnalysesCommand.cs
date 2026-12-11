using CloudSharp.Core.UseCases.Files;
using FluentValidation;

namespace CloudSharp.Core.UseCases.FileAnalyses.Planning;

/// <summary>Worker가 생성된 파일의 첫 분석을 계획한다.</summary>
public sealed record PlanFileAnalysesCommand(Guid FilePublicId);

internal sealed class PlanFileAnalysesCommandValidator : AbstractValidator<PlanFileAnalysesCommand>
{
    public PlanFileAnalysesCommandValidator()
    {
        RuleFor(command => command.FilePublicId).RequireFilePublicId();
    }
}
