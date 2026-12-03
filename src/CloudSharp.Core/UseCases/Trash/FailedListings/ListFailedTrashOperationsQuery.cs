using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Contents;
using CloudSharp.Core.UseCases.Mounts;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Trash.FailedListings;

/// <summary>시스템 관리자가 실패한 작업을 조회한다. Cursor는 저장 계층의 위치 토큰이다.</summary>
public sealed record ListFailedTrashOperationsQuery(
    AuthorizedAdminContext Admin,
    string? Cursor = null,
    int Limit = 50);

internal sealed class ListFailedTrashOperationsQueryValidator : AbstractValidator<ListFailedTrashOperationsQuery>
{
    public ListFailedTrashOperationsQueryValidator()
    {
        RuleFor(query => query.Admin).RequireAuthorizedAdminContext();
        RuleFor(query => query.Cursor).ValidateCursor();
        RuleFor(query => query.Limit).RequireContentPageLimit();
    }
}
