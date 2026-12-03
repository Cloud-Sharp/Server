using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Contents;
using CloudSharp.Core.UseCases.Mounts;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Trash.Listings;

/// <summary>FILES_READ 인가를 받은 Mount의 휴지통 루트를 조회한다. Cursor는 저장 계층의 위치 토큰이다.</summary>
public sealed record ListTrashQuery(
    AuthorizedMountContext Mount,
    string? Cursor = null,
    int Limit = 50,
    ContentEntryTypeFilter Type = ContentEntryTypeFilter.All,
    TrashListSort Sort = TrashListSort.TrashedAt,
    bool Descending = true);

public enum TrashListSort
{
    TrashedAt = 1,
    Name,
    Size,
}

internal sealed class ListTrashQueryValidator : AbstractValidator<ListTrashQuery>
{
    public ListTrashQueryValidator()
    {
        RuleFor(query => query.Mount).RequireAuthorizedMountContext();
        RuleFor(query => query.Cursor).ValidateCursor();
        RuleFor(query => query.Limit).RequireContentPageLimit();
        RuleFor(query => query.Type).RequireContentEntryType();

        RuleFor(query => query.Sort)
            .IsInEnum()
            .WithErrorCode(ErrorCodes.Content.ListSortInvalid)
            .WithMessage("Sort must be TRASHED_AT, NAME or SIZE.");
    }
}
