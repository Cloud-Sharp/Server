using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Spaces;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Tags.Details;

/// <summary>인가된 Space의 활성 태그 상세와 현재 버전을 조회한다.</summary>
public sealed record GetTagQuery(AuthorizedSpaceContext Space, Guid TagPublicId);

internal sealed class GetTagQueryValidator : AbstractValidator<GetTagQuery>
{
    public GetTagQueryValidator()
    {
        RuleFor(query => query.Space).RequireAuthorizedSpaceContext();
        RuleFor(query => query.TagPublicId).RequireTagPublicId();
    }
}
