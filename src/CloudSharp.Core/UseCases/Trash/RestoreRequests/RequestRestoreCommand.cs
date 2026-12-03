using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Folders;
using CloudSharp.Core.UseCases.Mounts;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Trash.RestoreRequests;

/// <summary>FILES_WRITE 인가를 받은 Mount에서 복원을 요청한다. 생략한 위치와 이름은 유지한다.</summary>
public sealed record RequestRestoreCommand(
    AuthorizedMountContext Mount,
    TrashTarget Target,
    RestoreParentChange? ParentFolderPublicId = null,
    RestoreNameChange? Name = null);

/// <summary>Value가 null이면 Mount 최상위로 복원한다.</summary>
public sealed record RestoreParentChange(Guid? Value);

/// <summary>Value가 null이면 명시적 null 입력이며 검증에 실패한다.</summary>
public sealed record RestoreNameChange(string? Value);

internal sealed class RequestRestoreCommandValidator : AbstractValidator<RequestRestoreCommand>
{
    public RequestRestoreCommandValidator()
    {
        RuleFor(command => command.Mount).RequireAuthorizedMountContext();
        RuleFor(command => command.Target).RequireTrashTarget();

        RuleFor(command => command.ParentFolderPublicId!.Value)
            .ValidateOptionalFolderPublicId()
            .OverridePropertyName("Restore.ParentFolderPublicId")
            .When(command => command.ParentFolderPublicId is not null);

        RuleFor(command => (command.Name!.Value ?? string.Empty).Trim())
            .SetValidator(new DirectoryEntryNameValidator())
            .OverridePropertyName("Restore.Name")
            .When(command => command.Name is not null);
    }
}
