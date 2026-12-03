using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Policies.Authorization;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Trash.AdminRetries;

/// <summary>시스템 관리자가 실패한 작업의 시도 수를 초기화하고 다시 시작하도록 요청한다.</summary>
public sealed record RetryTrashOperationCommand(
    AuthorizedAdminContext Admin,
    Guid OperationPublicId,
    string Reason);

internal sealed class RetryTrashOperationCommandValidator : AbstractValidator<RetryTrashOperationCommand>
{
    public RetryTrashOperationCommandValidator()
    {
        RuleFor(command => command.Admin).RequireAuthorizedAdminContext();
        RuleFor(command => command.OperationPublicId).RequireTrashOperationPublicId();

        RuleFor(command => command.Reason)
            .NotEmpty()
            .WithErrorCode(ErrorCodes.Admin.ReasonRequired)
            .WithMessage("Reason is required.");
    }
}
