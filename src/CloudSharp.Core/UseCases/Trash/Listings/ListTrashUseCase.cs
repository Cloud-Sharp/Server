using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Trash.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Trash.Listings;

public sealed class ListTrashUseCase : IUseCase<ListTrashQuery, TrashPageDto>
{
    public Task<Result<TrashPageDto>> ExecuteAsync(
        ListTrashQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = new ListTrashQueryValidator().Validate(query);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<TrashPageDto>());
        }

        throw new NotImplementedException();
    }
}
