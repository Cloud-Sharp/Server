using FluentValidation;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Mounts;

namespace CloudSharp.Core.UseCases.Shares.Disables;

public sealed record DisableShareLinkCommand(
    AuthorizedMountContext Mount,
    Guid ShareLinkPublicId,
    long ExpectedVersion);

internal sealed class DisableShareLinkCommandValidator : AbstractValidator<DisableShareLinkCommand>
{
    public DisableShareLinkCommandValidator()
    {
        RuleFor(input => input.Mount).RequireAuthorizedMountContext();
        RuleFor(input => input.ShareLinkPublicId).RequireShareLinkPublicId();
        RuleFor(input => input.ExpectedVersion).RequireExpectedVersion();
    }
}
