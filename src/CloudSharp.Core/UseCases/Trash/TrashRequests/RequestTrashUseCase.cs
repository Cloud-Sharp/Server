using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Trash.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Trash.TrashRequests;

public sealed class RequestTrashUseCase : IUseCase<RequestTrashCommand, TrashOperationDto>
{
    public Task<Result<TrashOperationDto>> ExecuteAsync(
        RequestTrashCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new RequestTrashCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<TrashOperationDto>());
        }

        throw new NotImplementedException();
    }
}
