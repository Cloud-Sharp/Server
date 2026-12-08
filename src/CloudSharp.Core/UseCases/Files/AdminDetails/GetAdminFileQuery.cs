using CloudSharp.Core.Policies.Authorization;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Files.AdminDetails;

public sealed record GetAdminFileQuery(AuthorizedAdminContext Admin, Guid FilePublicId);

internal sealed class GetAdminFileQueryValidator : AbstractValidator<GetAdminFileQuery>
{
    public GetAdminFileQueryValidator()
    {
        RuleFor(query => query.Admin).RequireAuthorizedAdminContext();
        RuleFor(query => query.FilePublicId).RequireFilePublicId();
    }
}
