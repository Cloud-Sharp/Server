using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Common.Tokens;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.ShareLinks;

internal sealed class ShareLinkAccessReader : IShareLinkAccessReader
{
    public Task<Result<ShareLinkAccessSnapshot?>> FindByTokenHashAsync(
        TokenHash tokenHash, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result<ShareLinkAccessSnapshot?>> FindByIdAsync(
        long shareLinkId, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
