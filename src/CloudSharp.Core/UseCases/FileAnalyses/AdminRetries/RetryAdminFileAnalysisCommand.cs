using CloudSharp.Core.Policies.Authorization;
using FluentValidation;

namespace CloudSharp.Core.UseCases.FileAnalyses.AdminRetries;

/// <summary>시스템 관리자가 재시도 사유를 남기고 최신 실패·부분 성공 분석을 다시 계획한다.</summary>
public sealed record RetryAdminFileAnalysisCommand(
    AuthorizedAdminContext Admin,
    Guid AnalysisPublicId,
    string Reason);

internal sealed class RetryAdminFileAnalysisCommandValidator : AbstractValidator<RetryAdminFileAnalysisCommand>
{
    public RetryAdminFileAnalysisCommandValidator()
    {
        RuleFor(command => command.Admin).RequireAuthorizedAdminContext();
        RuleFor(command => command.AnalysisPublicId).RequireAnalysisPublicId();
        RuleFor(command => command.Reason).RequireAdminReason();
    }
}
