using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.ShareLinks;

internal sealed class ShareLinkDownloadCounter : IShareLinkDownloadCounter
{
    public Task<Result> IncrementAttemptAsync(long shareLinkId, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result<bool>> TryIncrementCompletedAsync(long shareLinkId, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result> TouchAccessAsync(
        long shareLinkId,
        DateTimeOffset accessedAt,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
