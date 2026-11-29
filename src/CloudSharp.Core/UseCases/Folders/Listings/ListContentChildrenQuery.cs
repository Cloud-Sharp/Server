using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Mounts;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Folders.Listings;

/// <summary>
/// FILES_READ 인가를 받은 위치의 하위 항목을 조회한다. FolderPublicId가 null이면 Mount 최상위다.
/// Cursor는 저장 계층의 위치 토큰이다.
/// </summary>
public sealed record ListContentChildrenQuery(
    AuthorizedMountContext Mount,
    Guid? FolderPublicId = null,
    string? Cursor = null,
    int Limit = 50,
    ContentChildrenType Type = ContentChildrenType.All,
    ContentChildrenSort Sort = ContentChildrenSort.UpdatedAt,
    bool Descending = true);

public enum ContentChildrenType
{
    All = 1,
    File,
    Folder,
}

public enum ContentChildrenSort
{
    Name = 1,
    Size,
    UpdatedAt,
}

internal sealed class ListContentChildrenQueryValidator : AbstractValidator<ListContentChildrenQuery>
{
    public ListContentChildrenQueryValidator()
    {
        RuleFor(query => query.Mount).RequireAuthorizedMountContext();
        RuleFor(query => query.FolderPublicId).ValidateOptionalFolderPublicId();
        RuleFor(query => query.Cursor).ValidateCursor();

        RuleFor(query => query.Limit)
            .InclusiveBetween(1, 100)
            .WithErrorCode(ErrorCodes.Content.ListLimitInvalid)
            .WithMessage("Limit must be between 1 and 100.");

        RuleFor(query => query.Type)
            .IsInEnum()
            .WithErrorCode(ErrorCodes.Content.ListTypeInvalid)
            .WithMessage("Type must be ALL, FILE or FOLDER.");

        RuleFor(query => query.Sort)
            .IsInEnum()
            .WithErrorCode(ErrorCodes.Content.ListSortInvalid)
            .WithMessage("Sort must be NAME, SIZE or UPDATED_AT.");
    }
}
