using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Mounts;
using CloudSharp.Core.UseCases.Spaces;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Contents.Searches;

/// <summary>인가된 Space에서 요청자가 읽을 수 있는 Mount의 콘텐츠를 검색한다.</summary>
public sealed record SearchSpaceContentQuery(
    AuthorizedSpaceContext Space,
    ContentSearchCriteria Criteria,
    string? Cursor = null,
    int Limit = 50);

internal sealed class SearchSpaceContentQueryValidator : AbstractValidator<SearchSpaceContentQuery>
{
    public SearchSpaceContentQueryValidator()
    {
        RuleFor(query => query.Space).RequireAuthorizedSpaceContext();
        RuleFor(query => query.Criteria)
            .NotNull()
            .WithErrorCode(ErrorCodes.Content.SearchCriteriaRequired)
            .WithMessage("Search criteria are required.")
            .SetValidator(new ContentSearchCriteriaValidator());

        RuleFor(query => query.Cursor).ValidateCursor();
        RuleFor(query => query.Limit).RequireContentPageLimit();
    }
}
