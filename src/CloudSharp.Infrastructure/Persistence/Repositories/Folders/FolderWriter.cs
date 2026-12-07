using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Domain.Folders;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Folders;

internal sealed class FolderWriter : IFolderWriter
{
    public Task<Result> AddAsync(Folder folder, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result> UpdateAsync(
        Folder folder,
        long expectedVersion,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
