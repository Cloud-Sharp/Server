using CloudSharp.Core.Abstractions.Persistence.Files;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Files;

internal sealed class FileAccessReader : IFileAccessReader
{
    public Task<Result<FileAccessReadSnapshot?>> FindByPublicIdAsync(
        long mountId, Guid filePublicId, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result<FileAccessReadSnapshot?>> FindByIdAsync(
        long fileId, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
