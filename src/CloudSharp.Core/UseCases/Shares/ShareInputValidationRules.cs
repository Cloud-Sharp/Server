using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.UseCases.Mounts;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Shares;

internal static class ShareInputValidationRules
{
    public static IRuleBuilderOptions<TInput, Guid> RequireShareLinkPublicId<TInput>(
        this IRuleBuilder<TInput, Guid> rule) =>
        rule.Must(MountInputValidationRules.IsPublicId)
            .WithErrorCode(ErrorCodes.ShareLink.PublicIdInvalid)
            .WithMessage("Share link public ID must be an RFC-variant UUIDv7.");

    public static IRuleBuilderOptions<TInput, string?> ValidateShareTitle<TInput>(
        this IRuleBuilder<TInput, string?> rule) =>
        rule.Must(title => title is null || title.Trim().Length is >= 1 and <= 255)
            .WithErrorCode(ErrorCodes.ShareLink.TitleInvalid)
            .WithMessage("Title must contain 1 to 255 characters after trimming.");

    public static IRuleBuilderOptions<TInput, DateTimeOffset?> ValidateShareExpiry<TInput>(
        this IRuleBuilder<TInput, DateTimeOffset?> rule,
        IClock clock) =>
        rule.Must(expiry => expiry is null || expiry > clock.UtcNow)
            .WithErrorCode(ErrorCodes.ShareLink.ExpiresAtInvalid)
            .WithMessage("Expiry must be in the future.");

    public static IRuleBuilderOptions<TInput, long?> ValidateShareDownloadLimit<TInput>(
        this IRuleBuilder<TInput, long?> rule) =>
        rule.Must(limit => limit is null or > 0)
            .WithErrorCode(ErrorCodes.ShareLink.MaxDownloadCountInvalid)
            .WithMessage("Maximum download count must be positive when provided.");

    public static IRuleBuilderOptions<TInput, string?> ValidateSharePassword<TInput>(
        this IRuleBuilder<TInput, string?> rule,
        int minimumLength = 1,
        bool required = false) =>
        rule.Must(password => password is null
                ? !required
                : !string.IsNullOrWhiteSpace(password) && password.Length >= minimumLength && password.Length <= 128)
            .WithErrorCode(ErrorCodes.User.PasswordInvalid)
            .WithMessage($"Password must contain {minimumLength} to 128 characters and must not be blank.");
}
