using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Folders;
using CloudSharp.Core.Domain.Memberships;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Contents.Dtos;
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
        long mountId = MountId,
        long spaceId = SpaceId)
    {
        var wasTrashed = status is ContentLifecycleStatus.Trashed or ContentLifecycleStatus.Restoring
            or ContentLifecycleStatus.Purging or ContentLifecycleStatus.Purged;
        var folder = Folder.Reconstitute(
            id, PublicId(400_000 + id), spaceId, mountId, parent?.Folder.Id, Actor().UserId,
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

    /// <summary>폴더와, 가까운 것부터 차례로 준 조상으로 저장소가 반환할 조상 사슬을 만든다.</summary>
    public static IReadOnlyList<FolderAncestor> AncestorChain(
        FolderReadSnapshot folder,
        IEnumerable<FolderReadSnapshot> ancestors) =>
        ancestors.Prepend(folder)
            .Select(node => new FolderAncestor(node.Folder.Id, node.Folder.PublicId, node.Folder.Name, node.Folder.Status))
            .ToArray();

    /// <summary>최상위 폴더부터 부모 폴더까지 차례로 준 폴더로 기대하는 위치를 만든다.</summary>
    public static IReadOnlyList<ContentAncestorDto> Ancestors(IEnumerable<FolderReadSnapshot> topToParent) =>
        topToParent.Select(node => new ContentAncestorDto(node.Folder.PublicId, node.Folder.Name)).ToArray();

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

internal sealed class RecordingFolderAncestryReader : IFolderAncestryReader
{
    private readonly Dictionary<(long MountId, long FolderId), IReadOnlyList<FolderAncestor>> _chains = [];

    public List<(long MountId, long FolderId)> Reads { get; } = [];
    public IError? Failure { get; set; }

    /// <summary>최상위부터 차례로 준 폴더마다 자신부터 최상위까지의 사슬을 등록한다.</summary>
    public void SeedChain(IReadOnlyList<FolderReadSnapshot> topToDeepest)
    {
        for (var index = 0; index < topToDeepest.Count; index++)
        {
            var folder = topToDeepest[index];
            _chains[(folder.Folder.MountId, folder.Folder.Id)] =
                FolderTestData.AncestorChain(folder, topToDeepest.Take(index).Reverse());
        }
    }

    public Task<Result<IReadOnlyList<FolderAncestor>>> ReadAsync(
        long mountId,
        long folderId,
        CancellationToken cancellationToken = default)
    {
        Reads.Add((mountId, folderId));
        return Task.FromResult(Failure is { } failure
            ? Result.Fail<IReadOnlyList<FolderAncestor>>(failure)
            : Result.Ok(_chains.GetValueOrDefault((mountId, folderId)) ?? []));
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
