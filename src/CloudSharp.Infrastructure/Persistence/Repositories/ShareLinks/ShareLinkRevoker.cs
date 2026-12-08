using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Domain.ShareLinks;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.ShareLinks;

internal sealed class ShareLinkRevoker : IShareLinkRevoker
{
    public Task<Result> RevokeForPurgedTargetsAsync(
        IReadOnlyCollection<ShareLinkTarget> targets,
        DateTimeOffset now,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
