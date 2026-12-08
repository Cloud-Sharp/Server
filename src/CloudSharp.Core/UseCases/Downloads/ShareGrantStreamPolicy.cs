using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Domain.Downloads;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.UseCases.Shares;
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

    public ShareGrantStreamPolicy(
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

    /// <summary>
    /// 발급 때의 정책 버전과 링크 상태, Space 상태, 공유 대상, 파일의 식별·위치·FL-03(SHARE)을 다시 확인한다.
    /// 정책 변경·비활성화·폐기·만료, 휴지통 이동, root 밖 이동, 탐지 상향은 다음 Range 요청부터 거부된다.
    /// </summary>
    public async Task<Result> CheckAsync(
        ShareGrantStreamContext grant,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(grant);

        if (AccessReader is null || FileReader is null || ScanPolicyReader is null || Grants is null
            || DownloadCounter is null || Clock is null)
        {
            return Result.Fail(CommonError.DependencyUnavailable());
        }

        var now = Clock.UtcNow;
        var readResult = await AccessReader.FindByIdAsync(grant.ShareLinkId, cancellationToken);
        if (readResult.IsFailed)
        {
            return Result.Fail(readResult.Errors);
        }

        var snapshot = readResult.Value;
        if (snapshot is null
            || snapshot.Link.Id != grant.ShareLinkId
            || snapshot.Link.Version != grant.PolicyVersion
            || snapshot.Link.GetEffectiveStatus(now) != ShareLinkStatus.Active
            || snapshot.SpaceStatus is not (SpaceStatus.Active or SpaceStatus.Archived)
            || !PublicShareAccessSupport.HasActiveTarget(snapshot))
        {
            return Result.Fail(FileUnavailable());
        }

        var fileResult = await FileReader.FindByIdAsync(grant.FileId, cancellationToken);
        if (fileResult.IsFailed)
        {
            return Result.Fail(fileResult.Errors);
        }

        var policyResult = await ScanPolicyReader.ReadAsync(cancellationToken);
        if (policyResult.IsFailed)
        {
            return Result.Fail(policyResult.Errors);
        }

        var link = snapshot.Link;
        if (!PublicShareAccessSupport.IsShareableFile(
                link, fileResult.Value, grant.FileId, grant.FilePublicId, policyResult.Value))
        {
            return Result.Fail(FileUnavailable());
        }

        if (grant.Purpose == DownloadGrantPurpose.Download && !grant.AttemptRecorded)
        {
            // 한도는 새 다운로드 시작에만 적용한다. 이미 시작한 grant의 이어받기는 한도 때문에 끊지 않는다.
            if (!link.CanDownload(now))
            {
                return Result.Fail(FileUnavailable());
            }

            await RecordAttemptAsync(grant, link.Id, cancellationToken);
        }

        return Result.Ok();
    }

    /// <summary>마지막 바이트가 포함된 응답을 끝까지 전송한 뒤 집계를 시도한다. 미리보기는 세지 않는다.</summary>
    public async Task<Result> RecordCompletionAsync(
        ShareGrantStreamContext grant,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(grant);

        if (Grants is null || DownloadCounter is null)
        {
            return Result.Fail(CommonError.DependencyUnavailable());
        }

        if (grant.Purpose != DownloadGrantPurpose.Download)
        {
            return Result.Ok();
        }

        var markResult = await Grants.TryMarkCompletionAsync(grant.GrantId, cancellationToken);
        if (markResult.IsSuccess && markResult.Value)
        {
            await DownloadCounter.TryIncrementCompletedAsync(grant.ShareLinkId, cancellationToken);
        }

        return Result.Ok();
    }

    /// <summary>grant에 첫 시도 표시를 남긴 요청만 시도 수를 올린다. 집계 실패는 전송을 막지 않는다.</summary>
    private async Task RecordAttemptAsync(ShareGrantStreamContext grant, long shareLinkId, CancellationToken cancellationToken)
    {
        var markResult = await Grants!.TryMarkAttemptAsync(grant.GrantId, cancellationToken);
        if (markResult.IsSuccess && markResult.Value)
        {
            await DownloadCounter!.IncrementAttemptAsync(shareLinkId, cancellationToken);
        }
    }

    private static ContentError FileUnavailable() =>
        new(ErrorCodes.Download.FileUnavailable, "The download is no longer available.");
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
