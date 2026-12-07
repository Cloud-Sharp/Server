using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Persistence.Spaces;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Contents.Dtos;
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
        var result = await ContentUseCaseSupport.ReadAncestryAsync(
            ancestryReader,
            mount,
            folderId,
            cancellationToken);
        if (result.IsFailed)
        {
            return Result.Fail<IReadOnlyList<FolderAncestor>>(result.Errors);
        }

        return result.Value.Any(ancestor => ancestor.Status != ContentLifecycleStatus.Active)
            ? Result.Fail<IReadOnlyList<FolderAncestor>>(InvalidStatus())
            : Result.Ok(result.Value);
    }

    internal static Task<Result> ConfirmActiveScopeAsync(
        IContentTreeLock treeLock,
        ISpaceAuthorizationReader spaceReader,
        AuthorizedMountContext mount,
        ContentTreeLockMode lockMode,
        CancellationToken cancellationToken) =>
        ContentUseCaseSupport.ConfirmActiveScopeAsync(
            treeLock,
            spaceReader,
            mount,
            lockMode,
            cancellationToken);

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

    internal static ContentError DepthExceeded() =>
        new(ErrorCodes.Folder.DepthExceeded,
            $"Folders cannot be nested deeper than {FolderDepthPolicy.MaxDepth} levels.");

    internal static ContentError NameConflict() =>
        new(ErrorCodes.Folder.NameConflict, "The destination already contains an entry with this name.");

    internal static FolderResultDto ToResult(
        AuthorizedMountContext mount,
        FolderReadSnapshot snapshot,
        Guid? parentFolderPublicId,
        IReadOnlyList<ContentAncestorDto> ancestors)
    {
        var folder = snapshot.Folder;
        return new FolderResultDto(
            new FolderDto(
                folder.PublicId,
                mount.Space.SpacePublicId,
                mount.MountPublicId,
                parentFolderPublicId,
                ancestors,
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
