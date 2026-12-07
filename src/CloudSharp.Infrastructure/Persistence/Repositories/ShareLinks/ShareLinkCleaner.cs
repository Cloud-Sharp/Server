using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.ShareLinks;

internal sealed class ShareLinkCleaner : IShareLinkCleaner
{
    public Task<Result<int>> DeleteEndedAsync(
        DateTimeOffset cutoff,
        int batchSize,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result> DeleteForPurgedContentAsync(
        DateTimeOffset purgedAtCutoff,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
