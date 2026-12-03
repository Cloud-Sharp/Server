using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Trash.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Trash.Processing;

public sealed class ProcessTrashOperationUseCase
    : IUseCase<ProcessTrashOperationCommand, ProcessTrashOperationResultDto>
{
    public Task<Result<ProcessTrashOperationResultDto>> ExecuteAsync(
        ProcessTrashOperationCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new ProcessTrashOperationCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<ProcessTrashOperationResultDto>());
        }

        throw new NotImplementedException();
    }
}
