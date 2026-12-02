using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.UseCases.Mounts;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Tags;

internal static class TagInputValidationRules
{
    public static IRuleBuilderOptions<TInput, Guid> RequireTagPublicId<TInput>(
        this IRuleBuilder<TInput, Guid> ruleBuilder) =>
        ruleBuilder
            .Must(MountInputValidationRules.IsPublicId)
            .WithErrorCode(ErrorCodes.Tag.PublicIdInvalid)
            .WithMessage("Tag public ID must be an RFC-variant UUIDv7.");

    public static IRuleBuilderOptions<TInput, long> RequireTagExpectedVersion<TInput>(
        this IRuleBuilder<TInput, long> ruleBuilder) =>
        ruleBuilder
            .GreaterThanOrEqualTo(1)
            .WithErrorCode(ErrorCodes.Tag.ExpectedVersionInvalid)
            .WithMessage("Expected version must be at least 1.");
}
