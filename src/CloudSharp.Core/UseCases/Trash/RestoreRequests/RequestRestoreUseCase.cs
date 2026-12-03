using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Trash.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Trash.RestoreRequests;

public sealed class RequestRestoreUseCase : IUseCase<RequestRestoreCommand, TrashOperationDto>
{
    public Task<Result<TrashOperationDto>> ExecuteAsync(
        RequestRestoreCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new RequestRestoreCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<TrashOperationDto>());
        }

        throw new NotImplementedException();
    }
}
