using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Contents;
using CloudSharp.Core.UseCases.Mounts;
using FluentValidation;

namespace CloudSharp.Core.UseCases.FileAnalyses.FailedListings;

/// <summary>인가된 Mount의 최신 실패·부분 성공 분석을 조회한다.</summary>
public sealed record ListFailedFileAnalysesQuery(
    AuthorizedMountContext Mount,
    FileAnalysisType? AnalysisType = null,
    string? Cursor = null,
    int Limit = 50);

internal sealed class ListFailedFileAnalysesQueryValidator : AbstractValidator<ListFailedFileAnalysesQuery>
{
    public ListFailedFileAnalysesQueryValidator()
    {
        RuleFor(query => query.Mount).RequireAuthorizedMountContext();
        RuleFor(query => query.AnalysisType).ValidateAnalysisType();
        RuleFor(query => query.Cursor).ValidateCursor();
        RuleFor(query => query.Limit).RequireContentPageLimit();
    }
}
