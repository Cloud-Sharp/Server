using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Trash.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Trash.FailedListings;

public sealed class ListFailedTrashOperationsUseCase
    : IUseCase<ListFailedTrashOperationsQuery, AdminTrashOperationPageDto>
{
    private ITrashOperationReader OperationReader { get; } = null!;

    public ListFailedTrashOperationsUseCase() { }

    internal ListFailedTrashOperationsUseCase(ITrashOperationReader operationReader)
    {
        OperationReader = operationReader;
    }

    public async Task<Result<AdminTrashOperationPageDto>> ExecuteAsync(
        ListFailedTrashOperationsQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = new ListFailedTrashOperationsQueryValidator().Validate(query);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<AdminTrashOperationPageDto>();
        }

        if (OperationReader is null)
        {
            return Result.Fail<AdminTrashOperationPageDto>(CommonError.DependencyUnavailable());
        }

        var pageResult = await OperationReader.ReadFailedPageAsync(query.Cursor, query.Limit, cancellationToken);
        if (pageResult.IsFailed)
        {
            return Result.Fail<AdminTrashOperationPageDto>(pageResult.Errors);
        }

        var items = pageResult.Value.Items
            .Select(TrashUseCaseSupport.ToAdminDto)
            .ToArray();
        return Result.Ok(new AdminTrashOperationPageDto(items, pageResult.Value.NextCursor));
    }
}
