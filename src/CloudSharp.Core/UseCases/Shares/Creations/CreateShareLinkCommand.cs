using FluentValidation;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Mounts;

namespace CloudSharp.Core.UseCases.Shares.Creations;

public sealed record CreateShareLinkCommand(
    AuthorizedMountContext Mount,
    ShareLinkTarget Target,
    string? Title = null,
    DateTimeOffset? ExpiresAt = null,
    string? Password = null,
    bool AllowPreview = true,
    bool AllowDownload = true,
    long? MaxDownloadCount = null)
{
    public override string ToString() => "CreateShareLinkCommand { Password = [redacted] }";
}

internal sealed class CreateShareLinkCommandValidator : AbstractValidator<CreateShareLinkCommand>
{
    public CreateShareLinkCommandValidator(IClock clock)
    {
        RuleFor(input => input.Mount).RequireAuthorizedMountContext();
        RuleFor(input => input.Target)
            .NotNull()
            .WithErrorCode(ErrorCodes.Content.InvalidReference)
            .WithMessage("Target is required.")
            .SetValidator(new ShareLinkTargetValidator());
        RuleFor(input => input.Title).ValidateShareTitle();
        RuleFor(input => input.ExpiresAt).ValidateShareExpiry(clock);
        RuleFor(input => input.Password).ValidateSharePassword(minimumLength: 8);
        RuleFor(input => input.MaxDownloadCount).ValidateShareDownloadLimit();
    }
}
