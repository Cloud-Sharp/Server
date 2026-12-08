using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.Domain.Tags;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Tags;

internal sealed class TagWriter : ITagWriter
{
    public Task<Result> AddAsync(Tag tag, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result> UpdateAsync(Tag tag, long expectedVersion, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
