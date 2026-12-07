using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.Domain.Tags;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Tags;

internal sealed class FileTagWriter : IFileTagWriter
{
    public Task<Result> AddAsync(FileTag link, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result> UpdateAsync(FileTag link, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result> RemoveByTagAsync(long tagId, DateTimeOffset deletedAt, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result> MergeByTagAsync(
        long sourceTagId,
        long targetTagId,
        DateTimeOffset deletedAt,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
