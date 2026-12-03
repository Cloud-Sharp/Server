using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Trash.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Trash.FailedListings;

public sealed class ListFailedTrashOperationsUseCase
    : IUseCase<ListFailedTrashOperationsQuery, AdminTrashOperationPageDto>
{
    public Task<Result<AdminTrashOperationPageDto>> ExecuteAsync(
        ListFailedTrashOperationsQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = new ListFailedTrashOperationsQueryValidator().Validate(query);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<AdminTrashOperationPageDto>());
        }

        throw new NotImplementedException();
    }
}
