using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Trash.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Trash.AdminRetries;

public sealed class RetryTrashOperationUseCase : IUseCase<RetryTrashOperationCommand, TrashOperationDto>
{
    public Task<Result<TrashOperationDto>> ExecuteAsync(
        RetryTrashOperationCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new RetryTrashOperationCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<TrashOperationDto>());
        }

        throw new NotImplementedException();
    }
}
