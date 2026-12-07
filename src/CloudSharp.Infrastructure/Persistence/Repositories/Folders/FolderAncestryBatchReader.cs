using CloudSharp.Core.Abstractions.Persistence.Folders;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Folders;

internal sealed class FolderAncestryBatchReader : IFolderAncestryBatchReader
{
    public Task<Result<IReadOnlyDictionary<long, IReadOnlyList<FolderAncestor>>>> ReadAsync(
        long spaceId,
        IReadOnlyCollection<long> folderIds,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
