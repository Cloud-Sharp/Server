using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Domain.ShareLinks;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.ShareLinks;

internal sealed class ShareLinkWriter : IShareLinkWriter
{
    public Task<Result<long>> AddAsync(ShareLink link, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result> UpdateAsync(
        ShareLink link, long expectedVersion, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
