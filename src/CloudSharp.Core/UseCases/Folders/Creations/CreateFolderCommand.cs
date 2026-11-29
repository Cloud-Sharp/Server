using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Mounts;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Folders.Creations;

/// <summary>FILES_WRITE 인가를 받은 Mount에 폴더를 생성한다. ParentFolderPublicId가 null이면 Mount 최상위다.</summary>
public sealed record CreateFolderCommand(
    AuthorizedMountContext Mount,
    Guid? ParentFolderPublicId,
    string Name);

internal sealed class CreateFolderCommandValidator : AbstractValidator<CreateFolderCommand>
{
    public CreateFolderCommandValidator()
    {
        RuleFor(command => command.Mount).RequireAuthorizedMountContext();
        RuleFor(command => command.ParentFolderPublicId).ValidateOptionalFolderPublicId();

        RuleFor(command => (command.Name ?? string.Empty).Trim())
            .SetValidator(new DirectoryEntryNameValidator())
            .OverridePropertyName(nameof(CreateFolderCommand.Name));
    }
}
