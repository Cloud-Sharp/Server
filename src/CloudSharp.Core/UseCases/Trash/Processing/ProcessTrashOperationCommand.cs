using CloudSharp.Core.Common.Errors;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Trash.Processing;

/// <summary>Worker가 전달받은 작업을 지정한 lease 소유자로 처리한다.</summary>
public sealed record ProcessTrashOperationCommand(Guid OperationPublicId, string WorkerId);

internal sealed class ProcessTrashOperationCommandValidator : AbstractValidator<ProcessTrashOperationCommand>
{
    public ProcessTrashOperationCommandValidator()
    {
        RuleFor(command => command.OperationPublicId).RequireTrashOperationPublicId();

        RuleFor(command => command.WorkerId)
            .Must(workerId => !string.IsNullOrWhiteSpace(workerId) && workerId.Length <= 100)
            .WithErrorCode(ErrorCodes.Trash.WorkerIdInvalid)
            .WithMessage("Worker ID must be non-blank and at most 100 characters.");
    }
}
