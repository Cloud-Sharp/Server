using CloudSharp.Core.Abstractions.Persistence.Folders;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Folders;

internal sealed class FolderHeightReader : IFolderHeightReader
{
    public Task<Result<bool>> ExceedsAsync(
        long mountId,
        long folderId,
        int maxHeight,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
