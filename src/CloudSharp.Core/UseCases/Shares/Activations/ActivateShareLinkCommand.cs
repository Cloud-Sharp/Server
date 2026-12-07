using FluentValidation;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Mounts;

namespace CloudSharp.Core.UseCases.Shares.Activations;

public sealed record ActivateShareLinkCommand(
    AuthorizedMountContext Mount,
    Guid ShareLinkPublicId,
    long ExpectedVersion);

internal sealed class ActivateShareLinkCommandValidator : AbstractValidator<ActivateShareLinkCommand>
{
    public ActivateShareLinkCommandValidator()
    {
        RuleFor(input => input.Mount).RequireAuthorizedMountContext();
        RuleFor(input => input.ShareLinkPublicId).RequireShareLinkPublicId();
        RuleFor(input => input.ExpectedVersion).RequireExpectedVersion();
    }
}
