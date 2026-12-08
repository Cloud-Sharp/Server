using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Memberships;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Shares.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Shares;

internal static class ShareLinkUseCaseSupport
{
    /// <summary>관리 응답은 저장 상태가 아니라 유효 상태와 조회 시점의 대상·생성자, 관찰한 버전을 담는다.</summary>
    internal static ShareLinkDto ToDto(
        ShareLink link,
        ShareLinkTargetSnapshot target,
        Guid createdByPublicId,
        string? createdByDisplayName,
        DateTimeOffset now) =>
        new(
            link.PublicId,
            link.Title,
            new ShareLinkTargetDto(link.Target.Type, target.PublicId, target.Name, target.Status),
            link.GetEffectiveStatus(now),
            link.PasswordHash is not null,
            link.AllowPreview,
            link.AllowDownload,
            link.ExpiresAt,
            link.MaxDownloadCount,
            link.DownloadCompletedCount,
            new ShareLinkCreatorDto(createdByPublicId, createdByDisplayName),
            link.LastAccessedAt,
            link.CreatedAt,
            link.UpdatedAt);

    /// <summary>변경 유즈케이스는 대상·생성자를 조회 시점의 snapshot으로 쓰고 버전은 도메인이 올린 값으로 응답한다.</summary>
    internal static ShareLinkResultDto ToResult(
        ShareLink link,
        ShareLinkReadSnapshot snapshot,
        DateTimeOffset now) =>
        new(ToDto(link, snapshot.Target, snapshot.CreatedByPublicId, snapshot.CreatedByDisplayName, now), link.Version);

    /// <summary>경로의 Mount 밖에 있는 링크는 미존재와 같다. 저장소가 Mount 조건을 지키지 않아도 여기서 가린다.</summary>
    internal static Result<ShareLinkReadSnapshot> RequireInMount(
        ShareLinkReadSnapshot? snapshot,
        AuthorizedMountContext mount,
        Guid shareLinkPublicId)
    {
        if (snapshot is null
            || snapshot.Link.PublicId != shareLinkPublicId
            || snapshot.Link.MountId != mount.MountId
            || snapshot.Link.SpaceId != mount.Space.SpaceId)
        {
            return Result.Fail<ShareLinkReadSnapshot>(CommonError.ResourceNotFound());
        }

        return Result.Ok(snapshot);
    }

    /// <summary>끝난 링크는 유효 상태로 판정하므로 저장 상태가 ACTIVE·DISABLED여도 만료 시각이 지났으면 거부한다.</summary>
    internal static Result ConfirmLive(ShareLink link, DateTimeOffset now) =>
        link.GetEffectiveStatus(now) switch
        {
            ShareLinkStatus.Revoked => Result.Fail(ShareLinkError.Revoked()),
            ShareLinkStatus.Expired => Result.Fail(ShareLinkError.Expired()),
            _ => Result.Ok(),
        };

    /// <summary>
    /// 결과 정책이 허용하는 접근은 요청자가 그 Mount에서 직접 할 수 있어야 한다. 비활성화와 폐기는 노출을
    /// 줄이므로 확인하지 않는다.
    /// </summary>
    internal static Result ConfirmPolicyWithinPermissions(AuthorizedMountContext mount, ShareLinkPolicy policy)
    {
        var missing = (policy.AllowDownload && !mount.EffectivePermissions.Contains(SpacePermission.FilesDownload))
            || (policy.AllowPreview && !mount.EffectivePermissions.Contains(SpacePermission.FilesPreview));
        return missing ? Result.Fail(SpaceAuthorizationError.PermissionDenied()) : Result.Ok();
    }

    /// <summary>도메인 불변 조건 위반은 상태 불일치로, 그 밖의 도메인 오류는 그대로 반환한다.</summary>
    internal static Result<T> TranslateDomainFailure<T>(IEnumerable<IError> errors)
    {
        var materialized = errors.ToArray();
        var invariantBroken = materialized.Any(error =>
            HasCode(error, ErrorCodes.ShareLink.InvalidState) || HasCode(error, ErrorCodes.ShareLink.InvalidTarget));
        return invariantBroken ? Result.Fail<T>(CommonError.RequestConflict()) : Result.Fail<T>(materialized);
    }

    private static bool HasCode(IError error, string code) =>
        error.Metadata.TryGetValue(CloudSharpError.ErrorCodeMetadataKey, out var value)
        && Equals(value, code);
}
