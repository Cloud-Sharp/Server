using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Domain.Downloads;
using FluentResults;

namespace CloudSharp.Core.UseCases.Downloads;

/// <summary>공유 grant의 각 Range 요청에서 링크 정책과 파일 접근을 다시 확인한다.</summary>
public sealed class ShareGrantStreamPolicy
{
    private IShareLinkAccessReader AccessReader { get; } = null!;
    private IFileAccessReader FileReader { get; } = null!;
    private IMalwareScanPolicyReader ScanPolicyReader { get; } = null!;
    private IShareDownloadGrantStore Grants { get; } = null!;
    private IShareLinkDownloadCounter DownloadCounter { get; } = null!;
    private IClock Clock { get; } = null!;

    public ShareGrantStreamPolicy() { }

    internal ShareGrantStreamPolicy(
        IShareLinkAccessReader accessReader,
        IFileAccessReader fileReader,
        IMalwareScanPolicyReader scanPolicyReader,
        IShareDownloadGrantStore grants,
        IShareLinkDownloadCounter downloadCounter,
        IClock clock)
    {
        AccessReader = accessReader;
        FileReader = fileReader;
        ScanPolicyReader = scanPolicyReader;
        Grants = grants;
        DownloadCounter = downloadCounter;
        Clock = clock;
    }

    public Task<Result> CheckAsync(
        ShareGrantStreamContext grant,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(grant);

        throw new NotImplementedException();
    }

    /// <summary>마지막 바이트가 포함된 응답을 끝까지 전송한 뒤 집계를 시도한다.</summary>
    public Task RecordCompletionAsync(
        ShareGrantStreamContext grant,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(grant);

        throw new NotImplementedException();
    }
}

/// <summary>Download가 검증한 grant의 공유 정책 재검사에 필요한 정보다.</summary>
public sealed record ShareGrantStreamContext(
    Guid GrantId,
    long ShareLinkId,
    long FileId,
    Guid FilePublicId,
    long PolicyVersion,
    DownloadGrantPurpose Purpose,
    bool AttemptRecorded);
