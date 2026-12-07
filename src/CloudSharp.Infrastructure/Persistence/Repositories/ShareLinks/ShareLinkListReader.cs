using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.ShareLinks;

internal sealed class ShareLinkListReader : IShareLinkListReader
{
    public Task<Result<ShareLinkReadPage>> ReadPageAsync(
        ShareLinkListCriteria criteria, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
