using CloudSharp.Core.Domain.Downloads;
using FluentResults;

namespace CloudSharp.Core.UseCases.Downloads;

/// <summary>공유 grant의 각 Range 요청에서 링크 정책과 파일 접근을 다시 확인한다.</summary>
public sealed class ShareGrantStreamPolicy
{
    public Task<Result> CheckAsync(
        ShareGrantStreamContext grant,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(grant);

        throw new NotImplementedException();
    }
}

/// <summary>Download가 검증한 grant의 공유 정책 재검사에 필요한 정보다.</summary>
public sealed record ShareGrantStreamContext(
    long ShareLinkId,
    long FileId,
    long PolicyVersion,
    DownloadGrantPurpose Purpose,
    bool AttemptRecorded);
