using FluentValidation;

namespace CloudSharp.Core.UseCases.FileAnalyses.Recoveries;

/// <summary>전달·계획이 누락됐거나 멈춘 분석을 복구하는 주기 Worker 입력이다.</summary>
public sealed record RecoverFileAnalysesCommand;

internal sealed class RecoverFileAnalysesCommandValidator : AbstractValidator<RecoverFileAnalysesCommand>
{
}
