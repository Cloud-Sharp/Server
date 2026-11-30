using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Folders;
using CloudSharp.Core.UseCases.Mounts;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Files.MetadataUpdates;

/// <summary>FILES_WRITE 인가를 받은 Mount 안에서 파일 이름과 위치를 바꾼다. 생략한 변경 값은 유지한다.</summary>
public sealed record UpdateFileCommand(
    AuthorizedMountContext Mount,
    Guid FilePublicId,
    long ExpectedVersion,
    FileNameChange? Name = null,
    FileParentChange? ParentFolderPublicId = null);

/// <summary>Value가 null이면 명시적 null 입력이며 검증에 실패한다.</summary>
public sealed record FileNameChange(string? Value);

/// <summary>Value가 null이면 Mount 최상위로 이동한다.</summary>
public sealed record FileParentChange(Guid? Value);

internal sealed class UpdateFileCommandValidator : AbstractValidator<UpdateFileCommand>
{
    public UpdateFileCommandValidator()
    {
        RuleFor(command => command.Mount).RequireAuthorizedMountContext();
        RuleFor(command => command.FilePublicId).RequireFilePublicId();

        RuleFor(command => command.ExpectedVersion)
            .GreaterThanOrEqualTo(1)
            .WithErrorCode(ErrorCodes.File.ExpectedVersionInvalid)
            .WithMessage("Expected version must be at least 1.");

        RuleFor(command => command)
            .Must(command => command.Name is not null || command.ParentFolderPublicId is not null)
            .WithErrorCode(ErrorCodes.File.ChangesRequired)
            .WithMessage("File name or parent folder public ID must be supplied.");

        RuleFor(command => (command.Name!.Value ?? string.Empty).Trim())
            .SetValidator(new DirectoryEntryNameValidator())
            .OverridePropertyName(nameof(UpdateFileCommand.Name))
            .When(command => command.Name is not null);

        RuleFor(command => command.ParentFolderPublicId!.Value)
            .ValidateOptionalFolderPublicId()
            .OverridePropertyName(nameof(UpdateFileCommand.ParentFolderPublicId))
            .When(command => command.ParentFolderPublicId is not null);
    }
}
