using FluentValidation;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.UseCases.Contents;
using CloudSharp.Core.UseCases.Contents.Listings;
using CloudSharp.Core.UseCases.Folders;
using CloudSharp.Core.UseCases.Mounts;

namespace CloudSharp.Core.UseCases.Shares.Browsing;

/// <summary>토큰 형식 판정은 공개 접근 처리에서 미등록 링크와 동일한 404로 처리한다.</summary>
public sealed record BrowseShareLinkQuery(
    string ShareToken,
    string? Password = null,
    Guid? FolderPublicId = null,
    string? Cursor = null,
    int Limit = 50,
    ContentEntryTypeFilter Type = ContentEntryTypeFilter.All,
    ContentChildrenSort Sort = ContentChildrenSort.UpdatedAt,
    bool Descending = true)
{
    public override string ToString() => "BrowseShareLinkQuery { ShareToken = [redacted], Password = [redacted] }";
}

internal sealed class BrowseShareLinkQueryValidator : AbstractValidator<BrowseShareLinkQuery>
{
    public BrowseShareLinkQueryValidator()
    {
        RuleFor(input => input.Password).ValidateSharePassword();
        RuleFor(input => input.FolderPublicId).ValidateOptionalFolderPublicId();
        RuleFor(input => input.Cursor).ValidateCursor();
        RuleFor(input => input.Limit).RequireContentPageLimit();
        RuleFor(input => input.Type).RequireContentEntryType();
        RuleFor(input => input.Sort)
            .IsInEnum()
            .WithErrorCode(ErrorCodes.Content.ListSortInvalid)
            .WithMessage("Sort must be NAME, SIZE or UPDATED_AT.");
    }
}
