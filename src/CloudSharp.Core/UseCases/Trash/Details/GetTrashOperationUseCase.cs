using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Domain.Memberships;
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

    public async Task<Result<TrashOperationDto>> ExecuteAsync(
        GetTrashOperationQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = new GetTrashOperationQueryValidator().Validate(query);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<TrashOperationDto>();
        }

        if (OperationReader is null)
        {
            return Result.Fail<TrashOperationDto>(CommonError.DependencyUnavailable());
        }

        var readResult = await OperationReader.ReadAsync(query.Space.SpaceId, query.OperationPublicId, cancellationToken);
        if (readResult.IsFailed)
        {
            return Result.Fail<TrashOperationDto>(readResult.Errors);
        }

        var operation = readResult.Value;
        var isRequester = operation?.RequestedByUserId == query.Space.UserId;
        var canManage = query.Space.EffectivePermissions.Contains(SpacePermission.OperationsManage);
        if (operation is null || operation.SpaceId != query.Space.SpaceId || (!isRequester && !canManage))
        {
            return Result.Fail<TrashOperationDto>(CommonError.ResourceNotFound());
        }

        return Result.Ok(TrashUseCaseSupport.ToDto(operation));
    }
}
