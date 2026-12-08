using CloudSharp.Core.Abstractions.Persistence.Files;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Files;

internal sealed class FileAnnotationReader : IFileAnnotationReader
{
    public Task<Result<IReadOnlyDictionary<long, FileAnnotationSnapshot>>> ReadAsync(
        IReadOnlyCollection<long> fileIds,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
