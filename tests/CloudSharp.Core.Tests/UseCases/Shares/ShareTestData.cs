using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Tokens;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Memberships;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Policies.Authorization;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;
using FolderData = CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;
using LinkTarget = CloudSharp.Core.Domain.ShareLinks.ShareLinkTarget;

namespace CloudSharp.Core.Tests.UseCases.Shares;

internal static class ShareTestData
{
    public const string Password = "  review pass  ";
    public static readonly string ShareToken = TokenPrefixes.Get(TokenKind.ShareLink) + new string('A', 43);
    public static readonly TokenHash ShareTokenHash = TokenHash.Reconstitute("share-token-hash");
    public static readonly DateTimeOffset LinkUpdatedAt = Now.AddHours(-1);
    public static readonly Guid SharedFolderPublicId = PublicId(400_101);
    public static readonly Guid SharedFilePublicId = PublicId(450_801);

    public static AuthorizedMountContext Authorize(
        bool canDownload = true,
        SpaceStatus spaceStatus = SpaceStatus.Active,
        MountStatus mountStatus = MountStatus.Active)
    {
        var actor = Actor();
        var snapshot = MemberSnapshot(canDownload, spaceStatus);
        var mount = Mount(MountId, status: mountStatus);
        var query = new MountAuthorizationQuery(
            actor, snapshot.Space.PublicId, mount.PublicId, [SpacePermission.FilesRead],
            [SpaceStatus.Active, SpaceStatus.Archived], [MountStatus.Active, MountStatus.Archived]);
        return MountAuthorizationPolicy.Evaluate(query, snapshot, mount).Value;
    }

    public static SpaceAuthorizationSnapshot MemberSnapshot(bool canDownload, SpaceStatus spaceStatus)
    {
        var permissions = new List<SpacePermission>
        {
            SpacePermission.SpaceView,
            SpacePermission.MountView,
            SpacePermission.FilesRead,
            SpacePermission.SharesView,
            SpacePermission.SharesManage,
        };
        if (canDownload)
        {
            permissions.Add(SpacePermission.FilesDownload);
        }

        return Member(Actor(), [Role(10_001, permissions: permissions)], spaceStatus: spaceStatus);
    }

    public static ShareLink StoredLink(
        ShareLinkStatus status = ShareLinkStatus.Active,
        ShareLinkPolicy? policy = null,
        LinkTarget? target = null,
        string? passwordHash = null,
        long completedCount = 0,
        long id = 501)
    {
        target ??= LinkTarget.Folder(SpaceId, MountId, 101);
        policy ??= new ShareLinkPolicy(Title: "Review", AllowPreview: false,
            ExpiresAt: status == ShareLinkStatus.Expired ? Now.AddHours(-2) : null);

        return ShareLink.Reconstitute(
            id, PublicId(800_000 + id), target.SpaceId, target.MountId, 81, ShareTokenHash, target, status, policy,
            passwordHash, completedCount + 1, completedCount, Now.AddMinutes(-20), 8,
            Now.AddDays(-8), LinkUpdatedAt, status == ShareLinkStatus.Disabled ? LinkUpdatedAt : null,
            status == ShareLinkStatus.Revoked ? LinkUpdatedAt : null);
    }

    public static ShareLink Copy(ShareLink link) =>
        ShareLink.Reconstitute(
            link.Id, link.PublicId, link.SpaceId, link.MountId, link.CreatedByUserId, link.TokenHash, link.Target,
            link.Status, link.Policy, link.PasswordHash, link.DownloadAttemptCount, link.DownloadCompletedCount,
            link.LastAccessedAt, link.Version, link.CreatedAt, link.UpdatedAt, link.DisabledAt, link.RevokedAt);

    public static ShareLinkReadSnapshot ReadSnapshot(
        ShareLink link, ContentLifecycleStatus status = ContentLifecycleStatus.Active) =>
        new(link, new ShareLinkTargetSnapshot(
            link.Target.FileId is long fileId ? PublicId(450_000 + fileId) : PublicId(400_000 + link.Target.FolderId!.Value),
            link.Target.Type == ShareLinkTargetType.File ? "Report.pdf" : "Documents", status),
            User(link.CreatedByUserId).PublicId, $"User {link.CreatedByUserId}");

    /// <summary>공유 root 자신이나 그 조상이 ACTIVE가 아니어서 공개 접근을 링크 없음과 같은 404로 가리는 경우다.</summary>
    public static IEnumerable<TestCaseData> InaccessibleShareRoots()
    {
        yield return new TestCaseData(
                FolderData.Snapshot(101, status: ContentLifecycleStatus.Trashed), Array.Empty<FolderAncestor>())
            .SetName("{m}(shared folder is in the trash)");
        var trashingParent = FolderData.Snapshot(100, status: ContentLifecycleStatus.Trashing);
        yield return new TestCaseData(
                FolderData.Snapshot(101, parent: trashingParent), FolderData.AncestorChain(trashingParent, []))
            .SetName("{m}(shared folder ancestor is being trashed)");
    }

    public static void AssertError(ResultBase result, string code)
    {
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors.Single().Metadata[CloudSharpError.ErrorCodeMetadataKey],
            Is.EqualTo(code));
    }

    public static void AssertValidationError(ResultBase result, string code, string property)
    {
        AssertError(result, code);
        Assert.That(result.Errors.Single().Metadata["PropertyName"], Is.EqualTo(property));
    }
}
