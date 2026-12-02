using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Spaces;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Tags.MetadataUpdates;

/// <summary>생략한 이름이나 색상은 null로 전달하며 기존 값을 유지한다.</summary>
public sealed record UpdateTagCommand(
    AuthorizedSpaceContext Space,
    Guid TagPublicId,
    long ExpectedVersion,
    string? Name = null,
    string? Color = null);

internal sealed class UpdateTagCommandValidator : AbstractValidator<UpdateTagCommand>
{
    public UpdateTagCommandValidator()
    {
        RuleFor(command => command.Space).RequireAuthorizedSpaceContext();
        RuleFor(command => command.TagPublicId).RequireTagPublicId();
        RuleFor(command => command.ExpectedVersion).RequireTagExpectedVersion();

        RuleFor(command => command)
            .Must(command => command.Name is not null || command.Color is not null)
            .WithErrorCode(ErrorCodes.Tag.ChangesRequired)
            .WithMessage("Tag name or color must be supplied.");

        RuleFor(command => command.Name!.Trim())
            .SetValidator(new TagNameValidator())
            .OverridePropertyName(nameof(UpdateTagCommand.Name))
            .When(command => command.Name is not null);

        RuleFor(command => command.Color!)
            .SetValidator(new TagColorValidator())
            .When(command => command.Color is not null);
    }
}
