using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Folders;
using CloudSharp.Core.Domain.Memberships;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Policies.Authorization;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;

namespace CloudSharp.Core.Tests.UseCases.Folders;

internal static class FolderTestData
{
    public const long MountId = 301;

    public static AuthorizedMountContext ReadContext(
        SpaceStatus spaceStatus = SpaceStatus.Active,
        MountStatus mountStatus = MountStatus.Active) =>
        Authorize(SpacePermission.FilesRead, spaceStatus, mountStatus);

    public static AuthorizedMountContext WriteContext() => Authorize(SpacePermission.FilesWrite);

    private static AuthorizedMountContext Authorize(
        SpacePermission permission,
        SpaceStatus spaceStatus = SpaceStatus.Active,
        MountStatus mountStatus = MountStatus.Active)
    {
        var actor = Actor();
        var snapshot = Owner(actor, spaceStatus);
        var mount = Mount(MountId, status: mountStatus);
        var query = new MountAuthorizationQuery(
            actor,
            snapshot.Space.PublicId,
            mount.PublicId,
            [permission],
            permission == SpacePermission.FilesRead ? [SpaceStatus.Active, SpaceStatus.Archived] : [SpaceStatus.Active],
            permission == SpacePermission.FilesRead ? [MountStatus.Active, MountStatus.Archived] : [MountStatus.Active]);
        return MountAuthorizationPolicy.Evaluate(query, snapshot, mount).Value;
    }

    public static FolderReadSnapshot Snapshot(
        long id,
        string name = "Documents",
        FolderReadSnapshot? parent = null,
        ContentLifecycleStatus status = ContentLifecycleStatus.Active,
        long version = 7,
        long mountId = MountId)
    {
        var wasTrashed = status is ContentLifecycleStatus.Trashed or ContentLifecycleStatus.Purging or ContentLifecycleStatus.Purged;
        var folder = Folder.Reconstitute(
            id, PublicId(400_000 + id), SpaceId, mountId, parent?.Folder.Id, Actor().UserId,
            name, name.ToUpperInvariant(), status, status == ContentLifecycleStatus.Active ? null : 900,
            version, Now.AddDays(-3), Now.AddDays(-1),
            wasTrashed ? Now.AddDays(-2) : null, status == ContentLifecycleStatus.Purged ? Now.AddDays(-1) : null);
        return new FolderReadSnapshot(folder, parent?.Folder.PublicId);
    }

    /// <summary>Mount 최상위부터 <paramref name="depth"/>단계까지 이어진 활성 폴더를 위에서부터 차례로 반환한다.</summary>
    public static IReadOnlyList<FolderReadSnapshot> Chain(int depth)
    {
        var chain = new List<FolderReadSnapshot>(depth);
        FolderReadSnapshot? parent = null;
        for (var level = 1; level <= depth; level++)
        {
            parent = Snapshot(1_000 + level, name: $"Level {level}", parent: parent);
            chain.Add(parent);
        }

        return chain;
    }

    public static Folder Copy(Folder folder) =>
        Folder.Reconstitute(
            folder.Id, folder.PublicId, folder.SpaceId, folder.MountId, folder.ParentFolderId, folder.CreatedByUserId,
            folder.Name, folder.NormalizedName, folder.Status, folder.TrashOperationId, folder.Version, folder.CreatedAt,
            folder.UpdatedAt, folder.TrashedAt, folder.PurgedAt);

    public static void AssertError<T>(Result<T> result, string errorCode)
    {
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors.Single().Metadata[CloudSharpError.ErrorCodeMetadataKey], Is.EqualTo(errorCode));
    }

    public static void AssertValidationError<T>(Result<T> result, string errorCode, string propertyName)
    {
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors.Select(error => (
            Code: error.Metadata[CloudSharpError.ErrorCodeMetadataKey] as string,
            Property: error.Metadata["PropertyName"] as string)),
            Does.Contain((errorCode, propertyName)));
    }
}

internal sealed class RecordingFolderReader(params FolderReadSnapshot[] snapshots) : IFolderReader
{
    private readonly Dictionary<(long MountId, Guid PublicId), FolderReadSnapshot> _snapshots =
        snapshots.ToDictionary(snapshot => (snapshot.Folder.MountId, snapshot.Folder.PublicId));

    public List<(long MountId, Guid FolderPublicId)> Reads { get; } = [];
    public IError? Failure { get; set; }

    public void Seed(FolderReadSnapshot snapshot) =>
        _snapshots[(snapshot.Folder.MountId, snapshot.Folder.PublicId)] = snapshot;

    public Task<Result<FolderReadSnapshot?>> ReadAsync(
        long mountId,
        Guid folderPublicId,
        CancellationToken cancellationToken = default)
    {
        Reads.Add((mountId, folderPublicId));
        if (Failure is { } failure)
        {
            return Task.FromResult(Result.Fail<FolderReadSnapshot?>(failure));
        }

        var snapshot = _snapshots.GetValueOrDefault((mountId, folderPublicId));
        return Task.FromResult(Result.Ok(snapshot is null ? null : snapshot with { Folder = FolderTestData.Copy(snapshot.Folder) }));
    }
}
