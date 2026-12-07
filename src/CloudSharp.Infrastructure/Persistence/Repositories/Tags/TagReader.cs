using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.Domain.Tags;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Tags;

internal sealed class TagReader : ITagReader
{
    public Task<Result<Tag?>> ReadAsync(
        long spaceId,
        Guid tagPublicId,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result<IReadOnlyList<Tag>>> ReadForUpdateAsync(
        long spaceId,
        IReadOnlyCollection<Guid> tagPublicIds,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result<IReadOnlyList<Tag>>> ReadActiveForShareAsync(
        long spaceId,
        IReadOnlyCollection<Guid> tagPublicIds,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
