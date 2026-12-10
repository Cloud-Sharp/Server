using FluentResults;

namespace CloudSharp.Core.Abstractions.Messaging;

public interface IFileTagsChangedEventWriter
{
    Task<Result> AddAsync(Guid filePublicId, CancellationToken cancellationToken = default);
}
