using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.Domain.Tags;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Tags;

internal sealed class FileTagReader : IFileTagReader
{
    public Task<Result<IReadOnlyList<FileTag>>> ReadActiveAsync(long fileId, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
