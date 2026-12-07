using CloudSharp.Core.Abstractions.Persistence.Folders;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Folders;

internal sealed class FolderReader : IFolderReader
{
    public Task<Result<FolderReadSnapshot?>> ReadAsync(
        long mountId,
        Guid folderPublicId,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
