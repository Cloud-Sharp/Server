using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Mounts;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Folders.MetadataUpdates;

/// <summary>FILES_WRITE 인가를 받은 Mount 안에서 폴더 이름과 위치를 바꾼다. 변경 객체를 생략한 값은 유지한다.</summary>
public sealed record UpdateFolderCommand(
    AuthorizedMountContext Mount,
    Guid FolderPublicId,
    long ExpectedVersion,
    FolderNameChange? Name = null,
    FolderParentChange? ParentFolderPublicId = null);

/// <summary>Value가 null이면 명시적 null 입력이며 검증에 실패한다.</summary>
public sealed record FolderNameChange(string? Value);

/// <summary>Value가 null이면 Mount 최상위로 이동한다.</summary>
public sealed record FolderParentChange(Guid? Value);

internal sealed class UpdateFolderCommandValidator : AbstractValidator<UpdateFolderCommand>
{
    public UpdateFolderCommandValidator()
    {
        RuleFor(command => command.Mount).RequireAuthorizedMountContext();
        RuleFor(command => command.FolderPublicId).RequireFolderPublicId();

        RuleFor(command => command.ExpectedVersion)
            .GreaterThanOrEqualTo(1)
            .WithErrorCode(ErrorCodes.Folder.ExpectedVersionInvalid)
            .WithMessage("Expected version must be at least 1.");

        RuleFor(command => command)
            .Must(command => command.Name is not null || command.ParentFolderPublicId is not null)
            .WithErrorCode(ErrorCodes.Folder.ChangesRequired)
            .WithMessage("Folder name or parent folder public ID must be supplied.");

        RuleFor(command => (command.Name!.Value ?? string.Empty).Trim())
            .SetValidator(new DirectoryEntryNameValidator())
            .OverridePropertyName(nameof(UpdateFolderCommand.Name))
            .When(command => command.Name is not null);

        RuleFor(command => command.ParentFolderPublicId!.Value)
            .ValidateOptionalFolderPublicId()
            .OverridePropertyName(nameof(UpdateFolderCommand.ParentFolderPublicId))
            .When(command => command.ParentFolderPublicId is not null);
    }
}
