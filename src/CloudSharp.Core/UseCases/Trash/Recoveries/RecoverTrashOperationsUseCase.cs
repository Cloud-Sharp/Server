using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Trash.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Trash.Recoveries;

public sealed class RecoverTrashOperationsUseCase
    : IUseCase<RecoverTrashOperationsCommand, RecoverTrashOperationsResultDto>
{
    public Task<Result<RecoverTrashOperationsResultDto>> ExecuteAsync(
        RecoverTrashOperationsCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new RecoverTrashOperationsCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<RecoverTrashOperationsResultDto>());
        }

        throw new NotImplementedException();
    }
}
