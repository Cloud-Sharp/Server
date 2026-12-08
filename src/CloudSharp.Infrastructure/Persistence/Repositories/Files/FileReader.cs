using CloudSharp.Core.Abstractions.Persistence.Files;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Files;

internal sealed class FileReader : IFileReader
{
    public Task<Result<FileReadSnapshot?>> ReadAsync(
        long mountId,
        Guid filePublicId,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
