using CloudSharp.Core.Abstractions.Persistence.Folders;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Folders;

internal sealed class FolderAncestryReader : IFolderAncestryReader
{
    public Task<Result<IReadOnlyList<FolderAncestor>>> ReadAsync(
        long mountId,
        long folderId,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
