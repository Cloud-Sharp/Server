using FluentValidation;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Mounts;

namespace CloudSharp.Core.UseCases.Shares.PolicyUpdates;

/// <summary>변경 객체의 생략은 유지, 객체 안의 null은 해당 값을 제거한다.</summary>
public sealed record UpdateShareLinkCommand(
    AuthorizedMountContext Mount,
    Guid ShareLinkPublicId,
    long ExpectedVersion,
    ShareTitleChange? TitleChange = null,
    ShareExpiresAtChange? ExpiresAtChange = null,
    SharePasswordChange? PasswordChange = null,
    bool? AllowPreview = null,
    bool? AllowDownload = null,
    ShareMaxDownloadCountChange? MaxDownloadCountChange = null)
{
    public override string ToString() => "UpdateShareLinkCommand { PasswordChange = [redacted] }";
}

public sealed record ShareTitleChange(string? Value);

public sealed record ShareExpiresAtChange(DateTimeOffset? Value);

public sealed record ShareMaxDownloadCountChange(long? Value);

public abstract record SharePasswordChange
{
    private SharePasswordChange() { }

    public sealed record Set(string Value) : SharePasswordChange
    {
        public override string ToString() => "Set { Value = [redacted] }";
    }

    public sealed record Remove : SharePasswordChange;
}

internal sealed class UpdateShareLinkCommandValidator : AbstractValidator<UpdateShareLinkCommand>
{
    public UpdateShareLinkCommandValidator(IClock clock)
    {
        RuleFor(input => input.Mount).RequireAuthorizedMountContext();
        RuleFor(input => input.ShareLinkPublicId).RequireShareLinkPublicId();
        RuleFor(input => input.ExpectedVersion).RequireExpectedVersion();

        RuleFor(input => input)
            .Must(input => input.TitleChange is not null || input.ExpiresAtChange is not null ||
                input.PasswordChange is not null || input.AllowPreview.HasValue || input.AllowDownload.HasValue ||
                input.MaxDownloadCountChange is not null)
            .WithErrorCode(ErrorCodes.ShareLink.ChangesRequired)
            .WithMessage("At least one share link policy change is required.");

        RuleFor(input => input.TitleChange!.Value)
            .ValidateShareTitle()
            .OverridePropertyName("Title")
            .When(input => input.TitleChange is not null);

        RuleFor(input => input.ExpiresAtChange!.Value)
            .ValidateShareExpiry(clock)
            .OverridePropertyName("ExpiresAt")
            .When(input => input.ExpiresAtChange is not null);

        RuleFor(input => input.MaxDownloadCountChange!.Value)
            .ValidateShareDownloadLimit()
            .OverridePropertyName("MaxDownloadCount")
            .When(input => input.MaxDownloadCountChange is not null);

        RuleFor(input => ((SharePasswordChange.Set)input.PasswordChange!).Value)
            .ValidateSharePassword(minimumLength: 8, required: true)
            .OverridePropertyName("Password")
            .When(input => input.PasswordChange is SharePasswordChange.Set);
    }
}
