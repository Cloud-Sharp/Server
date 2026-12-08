using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Persistence.Spaces;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Contents.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases;

internal static class ContentUseCaseSupport
{
    internal static async Task<Result> ConfirmActiveScopeAsync(
        IContentTreeLock treeLock,
        ISpaceAuthorizationReader spaceReader,
        AuthorizedMountContext mount,
        ContentTreeLockMode lockMode,
        CancellationToken cancellationToken)
    {
        var lockResult = await treeLock.AcquireAsync(mount.MountId, lockMode, cancellationToken);
        if (lockResult.IsFailed)
        {
            return Result.Fail(lockResult.Errors);
        }

        var lockedMount = lockResult.Value;
        if (lockedMount is null || lockedMount.SpaceId != mount.Space.SpaceId)
        {
            return Result.Fail(CommonError.ResourceNotFound());
        }

        if (lockedMount.Status == MountStatus.Archived)
        {
            return Result.Fail(new ContentError(ErrorCodes.Mount.Archived, "Mount is archived."));
        }

        if (lockedMount.Status != MountStatus.Active)
        {
            return Result.Fail(CommonError.ResourceNotFound());
        }

        var spaceResult = await spaceReader.ReadAsync(
            mount.Space.SpacePublicId,
            mount.Space.UserId,
            cancellationToken);
        if (spaceResult.IsFailed)
        {
            return Result.Fail(spaceResult.Errors);
        }

        var snapshot = spaceResult.Value;
        if (snapshot is null
            || snapshot.Space.Id != mount.Space.SpaceId
            || snapshot.Space.PublicId != mount.Space.SpacePublicId
            || snapshot.Space.Id != lockedMount.SpaceId)
        {
            return Result.Fail(CommonError.ResourceNotFound());
        }

        return snapshot.Space.Status switch
        {
            SpaceStatus.Active => Result.Ok(),
            SpaceStatus.Archived => Result.Fail(new ContentError(ErrorCodes.Space.Archived, "Space is archived.")),
            _ => Result.Fail(CommonError.ResourceNotFound()),
        };
    }

    internal static async Task<Result<IReadOnlyList<FolderAncestor>>> ReadAncestryAsync(
        IFolderAncestryReader ancestryReader,
        AuthorizedMountContext mount,
        long folderId,
        CancellationToken cancellationToken)
    {
        var result = await ancestryReader.ReadAsync(mount.MountId, folderId, cancellationToken);
        if (result.IsFailed)
        {
            return Result.Fail<IReadOnlyList<FolderAncestor>>(result.Errors);
        }

        var chain = result.Value;
        if (chain.Count == 0 || chain[0].Id != folderId)
        {
            return Result.Fail<IReadOnlyList<FolderAncestor>>(CommonError.ResourceNotFound());
        }

        return Result.Ok(chain);
    }

    /// <summary>
    /// 부모 폴더의 조상 사슬을 읽어 최상위 폴더부터 부모 폴더까지의 위치를 반환한다. 부모가 없으면(Mount 최상위)
    /// 읽지 않고 빈 목록이다.
    /// </summary>
    internal static async Task<Result<IReadOnlyList<ContentAncestorDto>>> ReadAncestorsAsync(
        IFolderAncestryReader ancestryReader,
        AuthorizedMountContext mount,
        long? parentFolderId,
        CancellationToken cancellationToken)
    {
        if (parentFolderId is not { } parentId)
        {
            return Result.Ok<IReadOnlyList<ContentAncestorDto>>([]);
        }

        var chainResult = await ReadAncestryAsync(ancestryReader, mount, parentId, cancellationToken);
        return chainResult.IsFailed
            ? Result.Fail<IReadOnlyList<ContentAncestorDto>>(chainResult.Errors)
            : Result.Ok(ToAncestors(chainResult.Value));
    }

    /// <summary>부모 폴더부터 최상위까지의 사슬을 최상위 폴더부터 부모 폴더까지의 위치로 바꾼다.</summary>
    internal static IReadOnlyList<ContentAncestorDto> ToAncestors(IEnumerable<FolderAncestor> parentChain) =>
        parentChain.Reverse()
            .Select(ancestor => new ContentAncestorDto(ancestor.PublicId, ancestor.Name))
            .ToArray();
}
