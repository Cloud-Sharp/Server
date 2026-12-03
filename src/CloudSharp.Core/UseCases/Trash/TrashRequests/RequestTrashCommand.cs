using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Mounts;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Trash.TrashRequests;

/// <summary>FILES_WRITE 인가를 받은 Mount에서 파일 또는 폴더의 휴지통 이동을 요청한다.</summary>
public sealed record RequestTrashCommand(AuthorizedMountContext Mount, TrashTarget Target);

internal sealed class RequestTrashCommandValidator : AbstractValidator<RequestTrashCommand>
{
    public RequestTrashCommandValidator()
    {
        RuleFor(command => command.Mount).RequireAuthorizedMountContext();
        RuleFor(command => command.Target).RequireTrashTarget();
    }
}
