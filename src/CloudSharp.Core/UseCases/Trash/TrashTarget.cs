using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Core.UseCases.Mounts;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Trash;

public sealed record TrashTarget(ContentEntryType Type, Guid PublicId);

internal sealed class TrashTargetValidator : AbstractValidator<TrashTarget>
{
    public TrashTargetValidator()
    {
        RuleFor(target => target.Type)
            .IsInEnum()
            .WithErrorCode(ErrorCodes.Trash.TargetTypeInvalid)
            .WithMessage("Target type must be FILE or FOLDER.");

        RuleFor(target => target.PublicId)
            .Must(MountInputValidationRules.IsPublicId)
            .WithErrorCode(ErrorCodes.Content.InvalidReference)
            .WithMessage("Target public ID must be an RFC-variant UUIDv7.");
    }
}
