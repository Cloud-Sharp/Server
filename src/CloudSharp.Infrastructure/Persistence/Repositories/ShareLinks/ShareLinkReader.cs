using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.ShareLinks;

internal sealed class ShareLinkReader : IShareLinkReader
{
    public Task<Result<ShareLinkReadSnapshot?>> ReadAsync(
        long mountId, Guid shareLinkPublicId, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
