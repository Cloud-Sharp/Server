using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.UseCases.Mounts;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Trash;

internal static class TrashInputValidationRules
{
    public static IRuleBuilderOptions<TInput, TrashTarget> RequireTrashTarget<TInput>(
        this IRuleBuilder<TInput, TrashTarget> ruleBuilder) =>
        ruleBuilder
            .NotNull()
            .WithErrorCode(ErrorCodes.Content.InvalidReference)
            .WithMessage("Target is required.")
            .SetValidator(new TrashTargetValidator());

    public static IRuleBuilderOptions<TInput, Guid> RequireTrashOperationPublicId<TInput>(
        this IRuleBuilder<TInput, Guid> ruleBuilder) =>
        ruleBuilder
            .Must(MountInputValidationRules.IsPublicId)
            .WithErrorCode(ErrorCodes.Trash.OperationPublicIdInvalid)
            .WithMessage("Operation public ID must be an RFC-variant UUIDv7.");
}
