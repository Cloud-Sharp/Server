using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Domain.ShareLinks;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.ShareLinks;

internal sealed class ShareLinkMaintenanceReader : IShareLinkMaintenanceReader
{
    public Task<Result<IReadOnlyList<ShareLink>>> ReadDueAsync(
        DateTimeOffset now, int batchSize, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
