using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Spaces;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Trash.Details;

/// <summary>기본 접근 인가를 받은 Space에서 작업을 조회한다.</summary>
public sealed record GetTrashOperationQuery(AuthorizedSpaceContext Space, Guid OperationPublicId);

internal sealed class GetTrashOperationQueryValidator : AbstractValidator<GetTrashOperationQuery>
{
    public GetTrashOperationQueryValidator()
    {
        RuleFor(query => query.Space).RequireAuthorizedSpaceContext();
        RuleFor(query => query.OperationPublicId).RequireTrashOperationPublicId();
    }
}
