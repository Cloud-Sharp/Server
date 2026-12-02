using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Mounts;
using CloudSharp.Core.UseCases.Spaces;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Tags.Listings;

/// <summary>인가된 Space의 활성 태그를 조회한다. Cursor는 저장 계층의 위치 토큰이다.</summary>
public sealed record ListTagsQuery(
    AuthorizedSpaceContext Space,
    string? Cursor = null,
    int Limit = 50,
    TagListSort Sort = TagListSort.CreatedAt,
    bool Descending = true);

public enum TagListSort
{
    Name = 1,
    CreatedAt,
}

internal sealed class ListTagsQueryValidator : AbstractValidator<ListTagsQuery>
{
    public ListTagsQueryValidator()
    {
        RuleFor(query => query.Space).RequireAuthorizedSpaceContext();
        RuleFor(query => query.Cursor).ValidateCursor();

        RuleFor(query => query.Limit)
            .InclusiveBetween(1, 100)
            .WithErrorCode(ErrorCodes.Tag.ListLimitInvalid)
            .WithMessage("Limit must be between 1 and 100.");

        RuleFor(query => query.Sort)
            .IsInEnum()
            .WithErrorCode(ErrorCodes.Tag.ListSortInvalid)
            .WithMessage("Sort must be NAME or CREATED_AT.");
    }
}
