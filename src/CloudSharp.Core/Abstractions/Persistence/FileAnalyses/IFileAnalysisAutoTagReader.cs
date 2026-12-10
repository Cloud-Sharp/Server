using CloudSharp.Core.Domain.Tags;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.FileAnalyses;

public interface IFileAnalysisAutoTagReader
{
    Task<Result<Tag?>> FindActiveAsync(
        long spaceId,
        string magikaGroup,
        CancellationToken cancellationToken = default);
}
