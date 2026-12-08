using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Domain.DirectoryEntries;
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

    public async Task<Result<TrashPageDto>> ExecuteAsync(
        ListTrashQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = new ListTrashQueryValidator().Validate(query);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<TrashPageDto>();
        }

        if (TrashReader is null || AncestryReader is null)
        {
            return Result.Fail<TrashPageDto>(CommonError.DependencyUnavailable());
        }

        var pageResult = await TrashReader.ReadPageAsync(
            query.Mount.Space.SpaceId,
            query.Mount.MountId,
            query.Cursor,
            query.Limit,
            query.Type,
            query.Sort,
            query.Descending,
            cancellationToken);
        if (pageResult.IsFailed)
        {
            return Result.Fail<TrashPageDto>(pageResult.Errors);
        }

        var page = pageResult.Value;
        var ancestors = await ReadAncestorsAsync(page, query, cancellationToken);
        if (ancestors.IsFailed)
        {
            return Result.Fail<TrashPageDto>(ancestors.Errors);
        }

        var items = page.Items
            .Select(item => ToItem(item, ancestors.Value))
            .ToArray();
        return Result.Ok(new TrashPageDto(items, page.NextCursor));
    }

    private async Task<Result<IReadOnlyDictionary<long, IReadOnlyList<FolderAncestor>>>> ReadAncestorsAsync(
        TrashListReadPage page,
        ListTrashQuery query,
        CancellationToken cancellationToken)
    {
        var parentIds = page.Items
            .Where(item => item.OriginalParentFolderId is not null)
            .Select(item => item.OriginalParentFolderId!.Value)
            .Distinct()
            .ToArray();
        if (parentIds.Length == 0)
        {
            return Result.Ok<IReadOnlyDictionary<long, IReadOnlyList<FolderAncestor>>>(new Dictionary<long, IReadOnlyList<FolderAncestor>>());
        }

        var ancestryResult = await AncestryReader!.ReadAsync(query.Mount.Space.SpaceId, parentIds, cancellationToken);
        if (ancestryResult.IsFailed)
        {
            return Result.Fail<IReadOnlyDictionary<long, IReadOnlyList<FolderAncestor>>>(ancestryResult.Errors);
        }

        return Result.Ok(ancestryResult.Value);
    }

    private TrashItemDto ToItem(TrashRootReadSnapshot item, IReadOnlyDictionary<long, IReadOnlyList<FolderAncestor>> ancestors)
    {
        var chain = item.OriginalParentFolderId is { } parentId && ancestors.TryGetValue(parentId, out var found)
            ? found
            : [];
        return new TrashItemDto(
            item.Target.Type,
            item.Target.PublicId,
            item.Name,
            item.OriginalParentFolderPublicId,
            ContentUseCaseSupport.ToAncestors(chain),
            item.SizeBytes,
            ContentLifecycleStatus.Trashed,
            item.TrashedAt,
            item.TrashedAt + RetentionPeriod);
    }
}
