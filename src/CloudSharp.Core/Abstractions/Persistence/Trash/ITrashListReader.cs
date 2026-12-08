using CloudSharp.Core.UseCases.Contents;
using CloudSharp.Core.UseCases.Trash;
using CloudSharp.Core.UseCases.Trash.Listings;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.Trash;

public sealed record TrashRootReadSnapshot(
    TrashTarget Target,
    string Name,
    long? OriginalParentFolderId,
    Guid? OriginalParentFolderPublicId,
    long? SizeBytes,
    DateTimeOffset TrashedAt);

public sealed record TrashListReadPage(IReadOnlyList<TrashRootReadSnapshot> Items, string? NextCursor);

public interface ITrashListReader
{
    /// <summary>
    /// 지정 Mount에서 TRASH 작업의 대상인 TRASHED 루트만 읽는다. ALL은 폴더 그룹이 먼저이며
    /// SIZE에서 폴더 그룹은 NAME으로 정렬한다. 동률은 같은 방향의 PublicId로 정렬한다.
    /// </summary>
    Task<Result<TrashListReadPage>> ReadPageAsync(
        long spaceId, long mountId, string? cursor, int limit, ContentEntryTypeFilter type, TrashListSort sort,
        bool descending, CancellationToken cancellationToken = default);
}
