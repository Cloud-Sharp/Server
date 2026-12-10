using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Mounts;
using FluentValidation;

namespace CloudSharp.Core.UseCases.FileAnalyses.Retries;

/// <summary>인가된 Mount에서 최신 실패·부분 성공 분석의 재시도를 요청한다.</summary>
public sealed record RetryFileAnalysisCommand(AuthorizedMountContext Mount, Guid AnalysisPublicId);

internal sealed class RetryFileAnalysisCommandValidator : AbstractValidator<RetryFileAnalysisCommand>
{
    public RetryFileAnalysisCommandValidator()
    {
        RuleFor(command => command.Mount).RequireAuthorizedMountContext();
        RuleFor(command => command.AnalysisPublicId).RequireAnalysisPublicId();
    }
}
