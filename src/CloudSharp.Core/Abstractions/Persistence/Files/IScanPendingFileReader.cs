using FluentResults;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Abstractions.Persistence.Files;

public sealed record ScanPendingFileReadSnapshot(long AnalysisId, File File);

public interface IScanPendingFileReader
{
    Task<Result<IReadOnlyList<ScanPendingFileReadSnapshot>>> ReadAsync(
        DateTimeOffset cutoff,
        int batchSize,
        CancellationToken cancellationToken = default);
}
