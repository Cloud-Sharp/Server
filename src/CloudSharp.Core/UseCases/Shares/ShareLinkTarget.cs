using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.UseCases.Mounts;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Shares;

public sealed record ShareLinkTarget(ShareLinkTargetType Type, Guid PublicId);

internal sealed class ShareLinkTargetValidator : AbstractValidator<ShareLinkTarget>
{
    public ShareLinkTargetValidator()
    {
        RuleFor(target => target.Type)
            .IsInEnum()
            .WithErrorCode(ErrorCodes.ShareLink.TargetTypeInvalid)
            .WithMessage("Target type must be FILE or FOLDER.");

        RuleFor(target => target.PublicId)
            .Must(MountInputValidationRules.IsPublicId)
            .WithErrorCode(ErrorCodes.Content.InvalidReference)
            .WithMessage("Target public ID must be an RFC-variant UUIDv7.");
    }
}
