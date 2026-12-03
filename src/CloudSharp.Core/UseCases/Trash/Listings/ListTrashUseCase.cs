using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Trash.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Trash.Listings;

public sealed class ListTrashUseCase : IUseCase<ListTrashQuery, TrashPageDto>
{
    private ITrashListReader TrashReader { get; } = null!;
    private IFolderAncestryBatchReader AncestryReader { get; } = null!;
    private TimeSpan RetentionPeriod { get; }

    public ListTrashUseCase() { }

    internal ListTrashUseCase(
        ITrashListReader trashReader,
        IFolderAncestryBatchReader ancestryReader,
        TimeSpan retentionPeriod)
    {
        TrashReader = trashReader;
        AncestryReader = ancestryReader;
        RetentionPeriod = retentionPeriod;
    }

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
