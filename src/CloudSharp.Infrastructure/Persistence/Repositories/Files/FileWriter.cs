using CloudSharp.Core.Abstractions.Persistence.Files;
using FluentResults;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Files;

internal sealed class FileWriter : IFileWriter
{
    public Task<Result> UpdateAsync(
        File file,
        long expectedVersion,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
