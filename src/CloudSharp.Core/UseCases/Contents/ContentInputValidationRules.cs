using CloudSharp.Core.Common.Errors;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Contents;

internal static class ContentInputValidationRules
{
    public static IRuleBuilderOptions<TInput, int> RequireContentPageLimit<TInput>(
        this IRuleBuilder<TInput, int> ruleBuilder) =>
        ruleBuilder
            .InclusiveBetween(1, 100)
            .WithErrorCode(ErrorCodes.Content.ListLimitInvalid)
            .WithMessage("Limit must be between 1 and 100.");

    public static IRuleBuilderOptions<TInput, ContentEntryTypeFilter> RequireContentEntryType<TInput>(
        this IRuleBuilder<TInput, ContentEntryTypeFilter> ruleBuilder) =>
        ruleBuilder
            .IsInEnum()
            .WithErrorCode(ErrorCodes.Content.ListTypeInvalid)
            .WithMessage("Type must be ALL, FILE or FOLDER.");
}
