using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Spaces;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Tags.Creations;

public sealed record CreateTagCommand(AuthorizedSpaceContext Space, string Name, string Color);

internal sealed class CreateTagCommandValidator : AbstractValidator<CreateTagCommand>
{
    public CreateTagCommandValidator()
    {
        RuleFor(command => command.Space).RequireAuthorizedSpaceContext();

        RuleFor(command => (command.Name ?? string.Empty).Trim())
            .SetValidator(new TagNameValidator())
            .OverridePropertyName(nameof(CreateTagCommand.Name));

        RuleFor(command => command.Color)
            .NotNull()
            .WithErrorCode(ErrorCodes.Tag.InvalidColor)
            .WithMessage("Tag color is required.")
            .SetValidator(new TagColorValidator());
    }
}
