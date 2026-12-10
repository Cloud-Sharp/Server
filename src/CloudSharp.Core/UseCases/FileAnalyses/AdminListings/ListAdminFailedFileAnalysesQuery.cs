using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Contents;
using CloudSharp.Core.UseCases.Mounts;
using FluentValidation;

namespace CloudSharp.Core.UseCases.FileAnalyses.AdminListings;

/// <summary>시스템 관리자가 Space 구분 없이 최신 실패·부분 성공 분석을 조회한다.</summary>
public sealed record ListAdminFailedFileAnalysesQuery(
    AuthorizedAdminContext Admin,
    FileAnalysisType? AnalysisType = null,
    string? Cursor = null,
    int Limit = 50);

internal sealed class ListAdminFailedFileAnalysesQueryValidator : AbstractValidator<ListAdminFailedFileAnalysesQuery>
{
    public ListAdminFailedFileAnalysesQueryValidator()
    {
        RuleFor(query => query.Admin).RequireAuthorizedAdminContext();
        RuleFor(query => query.AnalysisType).ValidateAnalysisType();
        RuleFor(query => query.Cursor).ValidateCursor();
        RuleFor(query => query.Limit).RequireContentPageLimit();
    }
}
