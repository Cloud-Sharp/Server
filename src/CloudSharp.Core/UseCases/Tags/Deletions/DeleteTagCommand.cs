using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Spaces;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Tags.Deletions;

public sealed record DeleteTagCommand(AuthorizedSpaceContext Space, Guid TagPublicId, long ExpectedVersion);

internal sealed class DeleteTagCommandValidator : AbstractValidator<DeleteTagCommand>
{
    public DeleteTagCommandValidator()
    {
        RuleFor(command => command.Space).RequireAuthorizedSpaceContext();
        RuleFor(command => command.TagPublicId).RequireTagPublicId();
        RuleFor(command => command.ExpectedVersion).RequireTagExpectedVersion();
    }
}
