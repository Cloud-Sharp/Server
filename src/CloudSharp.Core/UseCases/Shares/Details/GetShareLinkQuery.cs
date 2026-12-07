using FluentValidation;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Mounts;

namespace CloudSharp.Core.UseCases.Shares.Details;

public sealed record GetShareLinkQuery(
    AuthorizedMountContext Mount,
    Guid ShareLinkPublicId);

internal sealed class GetShareLinkQueryValidator : AbstractValidator<GetShareLinkQuery>
{
    public GetShareLinkQueryValidator()
    {
        RuleFor(input => input.Mount).RequireAuthorizedMountContext();
        RuleFor(input => input.ShareLinkPublicId).RequireShareLinkPublicId();
    }
}
