using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Trash.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Trash.Details;

public sealed class GetTrashOperationUseCase : IUseCase<GetTrashOperationQuery, TrashOperationDto>
{
    private ITrashOperationReader OperationReader { get; } = null!;

    public GetTrashOperationUseCase() { }

    internal GetTrashOperationUseCase(ITrashOperationReader operationReader)
    {
        OperationReader = operationReader;
    }

    public Task<Result<TrashOperationDto>> ExecuteAsync(
        GetTrashOperationQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = new GetTrashOperationQueryValidator().Validate(query);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<TrashOperationDto>());
        }

        throw new NotImplementedException();
    }
}
