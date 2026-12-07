using CloudSharp.Core.Common.Tokens;
using CloudSharp.Core.Domain.Downloads;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.ShareLinks;

/// <summary>공유 링크에 바인딩된 단명 다운로드 권한이다.</summary>
public sealed record ShareDownloadGrantRegistration(
    Guid GrantId,
    long ShareLinkId,
    long FileId,
    Guid FilePublicId,
    TokenHash TokenHash,
    DownloadGrantPurpose Purpose,
    long PolicyVersion,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt);

public interface IShareDownloadGrantStore
{
    Task<Result> StoreAsync(ShareDownloadGrantRegistration grant, CancellationToken cancellationToken = default);

    /// <summary>시도 표시를 원자적으로 기록한다. 처음 표시한 호출에만 true를 반환한다.</summary>
    Task<Result<bool>> TryMarkAttemptAsync(Guid grantId, CancellationToken cancellationToken = default);

    /// <summary>완료 표시를 원자적으로 기록한다. 처음 표시한 호출에만 true를 반환한다.</summary>
    Task<Result<bool>> TryMarkCompletionAsync(Guid grantId, CancellationToken cancellationToken = default);
}
