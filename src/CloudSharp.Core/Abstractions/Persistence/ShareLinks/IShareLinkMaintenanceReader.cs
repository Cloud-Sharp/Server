using CloudSharp.Core.Domain.ShareLinks;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.ShareLinks;

public interface IShareLinkMaintenanceReader
{
    /// <summary>지정 시각까지 만료된 ACTIVE·DISABLED 링크를 만료 시각과 내부 ID 순서로 읽는다.</summary>
    Task<Result<IReadOnlyList<ShareLink>>> ReadDueAsync(
        DateTimeOffset now, int batchSize, CancellationToken cancellationToken = default);
}
