using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.UseCases.Mounts;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Files;

internal static class FileInputValidationRules
{
    public static IRuleBuilderOptions<TInput, Guid> RequireFilePublicId<TInput>(
        this IRuleBuilder<TInput, Guid> ruleBuilder) =>
        ruleBuilder
            .Must(MountInputValidationRules.IsPublicId)
            .WithErrorCode(ErrorCodes.Content.InvalidReference)
            .WithMessage("File public ID must be an RFC-variant UUIDv7.");
}
