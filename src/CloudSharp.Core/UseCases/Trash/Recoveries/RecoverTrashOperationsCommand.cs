using FluentValidation;

namespace CloudSharp.Core.UseCases.Trash.Recoveries;

/// <summary>재시도하거나 다시 전달할 휴지통 작업을 확인하는 주기 Worker 입력이다.</summary>
public sealed record RecoverTrashOperationsCommand;

internal sealed class RecoverTrashOperationsCommandValidator : AbstractValidator<RecoverTrashOperationsCommand>
{
}
