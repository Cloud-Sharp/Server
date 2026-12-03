using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Mounts;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Trash.PurgeRequests;

/// <summary>FILES_WRITE 인가를 받은 Mount에서 파일 또는 폴더의 영구 삭제를 요청한다.</summary>
public sealed record RequestPurgeCommand(AuthorizedMountContext Mount, TrashTarget Target);

internal sealed class RequestPurgeCommandValidator : AbstractValidator<RequestPurgeCommand>
{
    public RequestPurgeCommandValidator()
    {
        RuleFor(command => command.Mount).RequireAuthorizedMountContext();
        RuleFor(command => command.Target).RequireTrashTarget();
    }
}
