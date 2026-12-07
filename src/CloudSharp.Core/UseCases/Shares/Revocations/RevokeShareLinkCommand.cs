using FluentValidation;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Mounts;

namespace CloudSharp.Core.UseCases.Shares.Revocations;

public sealed record RevokeShareLinkCommand(
    AuthorizedMountContext Mount,
    Guid ShareLinkPublicId,
    long ExpectedVersion);

internal sealed class RevokeShareLinkCommandValidator : AbstractValidator<RevokeShareLinkCommand>
{
    public RevokeShareLinkCommandValidator()
    {
        RuleFor(input => input.Mount).RequireAuthorizedMountContext();
        RuleFor(input => input.ShareLinkPublicId).RequireShareLinkPublicId();
        RuleFor(input => input.ExpectedVersion).RequireExpectedVersion();
    }
}
