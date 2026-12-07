using FluentValidation;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Contents;
using CloudSharp.Core.UseCases.Mounts;

namespace CloudSharp.Core.UseCases.Shares.Listings;

/// <summary>Statuses가 null이면 ACTIVE와 DISABLED를 조회한다. Cursor는 저장 계층의 위치 토큰이다.</summary>
public sealed record ListShareLinksQuery(
    AuthorizedMountContext Mount,
    string? Cursor = null,
    int Limit = 50,
    IReadOnlyList<ShareLinkStatus>? Statuses = null,
    Guid? TargetPublicId = null,
    bool CreatedByMe = false,
    bool Descending = true);

internal sealed class ListShareLinksQueryValidator : AbstractValidator<ListShareLinksQuery>
{
    public ListShareLinksQueryValidator()
    {
        RuleFor(input => input.Mount).RequireAuthorizedMountContext();
        RuleFor(input => input.Cursor).ValidateCursor();
        RuleFor(input => input.Limit).RequireContentPageLimit();
        RuleFor(input => input.Statuses)
            .Must(statuses => statuses is null || (statuses.Count > 0 && statuses.All(Enum.IsDefined)))
            .WithErrorCode(ErrorCodes.ShareLink.StatusInvalid)
            .WithMessage("Statuses must contain valid share link statuses when provided.");
        RuleFor(input => input.TargetPublicId)
            .Must(id => id is null || MountInputValidationRules.IsPublicId(id.Value))
            .WithErrorCode(ErrorCodes.Content.InvalidReference)
            .WithMessage("Target public ID must be an RFC-variant UUIDv7.");
    }
}
