using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Policies.Authorization;
using FluentValidation;

namespace CloudSharp.Core.UseCases;

internal static class AdminInputValidationRules
{
    public static IRuleBuilderOptions<TInput, AuthorizedAdminContext> RequireAuthorizedAdminContext<TInput>(
        this IRuleBuilder<TInput, AuthorizedAdminContext> ruleBuilder) =>
        ruleBuilder
            .NotNull()
            .WithErrorCode(ErrorCodes.Admin.AuthorizationContextRequired)
            .WithMessage("Authorized admin context is required.");

    public static IRuleBuilderOptions<TInput, string> RequireAdminReason<TInput>(
        this IRuleBuilder<TInput, string> ruleBuilder) =>
        ruleBuilder
            .NotEmpty()
            .WithErrorCode(ErrorCodes.Admin.ReasonRequired)
            .WithMessage("Reason is required.");
}
