using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Policies.Authorization;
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
}
