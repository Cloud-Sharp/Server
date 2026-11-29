using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Folders.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Folders;

internal static class FolderUseCaseSupport
{
    internal static Result<FolderReadSnapshot> RequireVisible(
        FolderReadSnapshot? snapshot,
        AuthorizedMountContext mount,
        Guid folderPublicId)
    {
        if (snapshot is null
            || snapshot.Folder.PublicId != folderPublicId
            || snapshot.Folder.MountId != mount.MountId
            || snapshot.Folder.SpaceId != mount.Space.SpaceId
            || snapshot.Folder.Status is ContentLifecycleStatus.Purging or ContentLifecycleStatus.Purged)
        {
            return Result.Fail<FolderReadSnapshot>(CommonError.ResourceNotFound());
        }

        return Result.Ok(snapshot);
    }

    internal static async Task<Result<IReadOnlyList<FolderAncestor>>> ReadActiveAncestryAsync(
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

        return chain.Any(ancestor => ancestor.Status != ContentLifecycleStatus.Active)
            ? Result.Fail<IReadOnlyList<FolderAncestor>>(InvalidStatus())
            : Result.Ok(chain);
    }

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

    internal static Result<T> TranslateDomainFailure<T>(IEnumerable<IError> errors)
    {
        var materialized = errors.ToArray();
        return materialized.Any(error => HasCode(error, ErrorCodes.Content.InvalidState))
            ? Result.Fail<T>(CommonError.RequestConflict())
            : Result.Fail<T>(materialized);
    }

    internal static Result<T> TranslatePersistenceFailure<T>(IEnumerable<IError> errors)
    {
        var materialized = errors.ToArray();
        return materialized.Any(error => HasCode(error, ErrorCodes.Content.NameConflict))
            ? Result.Fail<T>(NameConflict())
            : Result.Fail<T>(materialized);
    }

    internal static ContentError InvalidStatus() =>
        new(ErrorCodes.Folder.InvalidStatus, "Operation requires the folder and its ancestors to be active.");

    internal static ContentError Cycle() =>
        new(ErrorCodes.Folder.Cycle, "A folder cannot be moved to itself or its descendant.");

    internal static ContentError NameConflict() =>
        new(ErrorCodes.Folder.NameConflict, "The destination already contains an entry with this name.");

    internal static FolderResultDto ToResult(
        AuthorizedMountContext mount,
        FolderReadSnapshot snapshot,
        Guid? parentFolderPublicId)
    {
        var folder = snapshot.Folder;
        return new FolderResultDto(
            new FolderDto(
                folder.PublicId,
                mount.Space.SpacePublicId,
                mount.MountPublicId,
                parentFolderPublicId,
                folder.Name,
                folder.Status,
                folder.CreatedAt,
                folder.UpdatedAt),
            folder.Version);
    }

    private static bool HasCode(IError error, string code) =>
        error.Metadata.TryGetValue(CloudSharpError.ErrorCodeMetadataKey, out var value)
        && Equals(value, code);
}
