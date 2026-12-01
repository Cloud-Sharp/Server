using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Mounts;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Contents.Searches;

/// <summary>FILES_READ 인가를 받은 Mount 안의 콘텐츠를 검색한다. Cursor는 저장 계층의 위치 토큰이다.</summary>
public sealed record SearchMountContentQuery(
    AuthorizedMountContext Mount,
    ContentSearchCriteria Criteria,
    string? Cursor = null,
    int Limit = 50);

internal sealed class SearchMountContentQueryValidator : AbstractValidator<SearchMountContentQuery>
{
    public SearchMountContentQueryValidator()
    {
        RuleFor(query => query.Mount).RequireAuthorizedMountContext();
        RuleFor(query => query.Criteria)
            .NotNull()
            .WithErrorCode(ErrorCodes.Content.SearchCriteriaRequired)
            .WithMessage("Search criteria are required.")
            .SetValidator(new ContentSearchCriteriaValidator());

        RuleFor(query => query.Cursor).ValidateCursor();
        RuleFor(query => query.Limit).RequireContentPageLimit();
    }
}
