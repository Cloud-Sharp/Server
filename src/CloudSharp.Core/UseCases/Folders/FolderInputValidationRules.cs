using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.UseCases.Mounts;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Folders;

internal static class FolderInputValidationRules
{
    private const string InvalidPublicIdMessage = "Folder public ID must be an RFC-variant UUIDv7.";

    public static IRuleBuilderOptions<TInput, Guid> RequireFolderPublicId<TInput>(
        this IRuleBuilder<TInput, Guid> ruleBuilder) =>
        ruleBuilder
            .Must(MountInputValidationRules.IsPublicId)
            .WithErrorCode(ErrorCodes.Content.InvalidReference)
            .WithMessage(InvalidPublicIdMessage);

    public static IRuleBuilderOptions<TInput, Guid?> ValidateOptionalFolderPublicId<TInput>(
        this IRuleBuilder<TInput, Guid?> ruleBuilder) =>
        ruleBuilder
            .Must(id => id is null || MountInputValidationRules.IsPublicId(id.Value))
            .WithErrorCode(ErrorCodes.Content.InvalidReference)
            .WithMessage(InvalidPublicIdMessage);
}
