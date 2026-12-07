using FluentResults;

namespace CloudSharp.Core.Abstractions.Storage;

public interface IFileStorageObjectChecker
{
    Task<Result<bool>> ExistsAsync(
        string storageProvider, string storageObjectKey, CancellationToken cancellationToken = default);
}
