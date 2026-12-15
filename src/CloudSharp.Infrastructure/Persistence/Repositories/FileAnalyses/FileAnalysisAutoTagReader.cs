using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Domain.Tags;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.FileAnalyses;

internal sealed class FileAnalysisAutoTagReader : IFileAnalysisAutoTagReader
{
    public Task<Result<Tag?>> FindByKeyForShareAsync(
        long spaceId,
        string autoTagKey,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result<Tag?>> FindActiveByNameForUpdateAsync(
        long spaceId,
        string normalizedName,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
