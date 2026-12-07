using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Domain.DirectoryEntries;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Folders;

/// <summary>RP-33 IFolderHeightReader.ExceedsAsync의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Category("Integration")]
[Category("FolderRepositoryContract")]
[NonParallelizable]
[Explicit]
public sealed class FolderHeightReaderIntegrationTests
{
    private FolderRepositoryTestDatabase? database;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        database = new FolderRepositoryTestDatabase("cloudsharp_folder_height_tests");
        await database.StartAsync();
    }

    [SetUp]
    public async Task SetUp()
    {
        await database!.ResetAsync();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        if (database is not null)
        {
            await database.DisposeAsync();
        }
    }

    [TestCase(ContentLifecycleStatus.Trashed)]
    [TestCase(ContentLifecycleStatus.Trashing)]
    [TestCase(ContentLifecycleStatus.Restoring)]
    public async Task ExceedsAsync_RP_33_DB_01_WithTrashedBranchAtDepthThree_ShouldCountBranch(
        ContentLifecycleStatus deepestStatus)
    {
        var mountId = database!.MountId;
        var root = await database.InsertFolderAsync(mountId, null, "R");
        await database.InsertFolderAsync(mountId, root.Id, "Ends at depth two");
        var middle = await database.InsertFolderAsync(mountId, root.Id, "Continues to depth three");
        await database.InsertFolderAsync(mountId, middle.Id, "Depth three", status: deepestStatus);
        await using var scope = database.CreateScope();
        await using var holder = await FolderRepositoryLocking.HoldAsync(scope, mountId, ContentTreeLockMode.Exclusive);

        var exceedsAtThree = FolderRepositoryAssertions.RequireSuccess(await scope.Heights.ExceedsAsync(mountId, root.Id, 3));
        var exceedsAtTwo = FolderRepositoryAssertions.RequireSuccess(await scope.Heights.ExceedsAsync(mountId, root.Id, 2));

        Assert.Multiple(() =>
        {
            Assert.That(exceedsAtThree, Is.False, "Height 3 does not exceed maxHeight 3.");
            Assert.That(exceedsAtTwo, Is.True, "Height 3 exceeds maxHeight 2.");
        });
        await holder.RollbackAsync();
    }

    [Test]
    public async Task ExceedsAsync_RP_33_DB_02_WithFileAndPurgingAndPurgedLeaves_ShouldNotCountLeaves()
    {
        var mountId = database!.MountId;
        var root = await database.InsertFolderAsync(mountId, null, "R");
        var parent = await database.InsertFolderAsync(mountId, root.Id, "P");
        await database.InsertFileAsync(mountId, parent.Id, "File leaf");
        await database.InsertFolderAsync(mountId, parent.Id, "Purging leaf", status: ContentLifecycleStatus.Purging);
        await database.InsertFolderAsync(mountId, parent.Id, "Purged leaf", status: ContentLifecycleStatus.Purged);
        await using var scope = database.CreateScope();
        await using var holder = await FolderRepositoryLocking.HoldAsync(scope, mountId, ContentTreeLockMode.Exclusive);

        var exceeds = FolderRepositoryAssertions.RequireSuccess(await scope.Heights.ExceedsAsync(mountId, root.Id, 2));

        Assert.That(exceeds, Is.False, "Height is R and P only.");
        await holder.RollbackAsync();
    }

    [TestCase(99, true)]
    [TestCase(100, false)]
    public async Task ExceedsAsync_RP_33_DB_03_WithHundredLevelActiveChain_ShouldCompareAgainstDepthLimit(
        int maxHeight,
        bool expected)
    {
        var mountId = database!.MountId;
        var chain = await database.InsertFolderChainAsync(mountId, null, 100);
        await using var scope = database.CreateScope();
        await using var holder = await FolderRepositoryLocking.HoldAsync(scope, mountId, ContentTreeLockMode.Exclusive);

        var exceeds = FolderRepositoryAssertions.RequireSuccess(await scope.Heights.ExceedsAsync(mountId, chain[0].Id, maxHeight));

        Assert.That(exceeds, Is.EqualTo(expected));
        await holder.RollbackAsync();
    }

    [TestCase(OutsideTarget.OtherMountRoot)]
    [TestCase(OutsideTarget.MissingFolder)]
    public async Task ExceedsAsync_RP_33_DB_04_WithFolderOutsideMount_ShouldReturnFalse(OutsideTarget target)
    {
        var mountId = database!.MountId;
        var otherRoot = await database.InsertFolderAsync(database.OtherMountId, null, "Other mount root");
        await database.InsertFolderAsync(database.OtherMountId, otherRoot.Id, "Other mount child");
        var targetFolderId = target switch
        {
            OutsideTarget.OtherMountRoot => otherRoot.Id,
            _ => otherRoot.Id + 1000,
        };
        await using var scope = database.CreateScope();
        await using var holder = await FolderRepositoryLocking.HoldAsync(scope, mountId, ContentTreeLockMode.Exclusive);

        var exceeds = FolderRepositoryAssertions.RequireSuccess(await scope.Heights.ExceedsAsync(mountId, targetFolderId, 1));

        Assert.That(exceeds, Is.False);
        await holder.RollbackAsync();
    }

    [Test]
    public async Task ExceedsAsync_RP_33_DB_05_WithTrashedFolderUnderPurgingFolder_ShouldStopAtPurgingSubtree()
    {
        var mountId = database!.MountId;
        var root = await database.InsertFolderAsync(mountId, null, "R");
        var parent = await database.InsertFolderAsync(mountId, root.Id, "P");
        var purging = await database.InsertFolderAsync(mountId, parent.Id, "G", status: ContentLifecycleStatus.Purging);
        await database.InsertFolderAsync(mountId, purging.Id, "H", status: ContentLifecycleStatus.Trashed);
        await using var scope = database.CreateScope();
        await using var holder = await FolderRepositoryLocking.HoldAsync(scope, mountId, ContentTreeLockMode.Exclusive);

        var exceeds = FolderRepositoryAssertions.RequireSuccess(await scope.Heights.ExceedsAsync(mountId, root.Id, 2));

        Assert.That(exceeds, Is.False, "Traversal stops at PURGING G and must not descend to TRASHED H.");
        await holder.RollbackAsync();
    }

    public enum OutsideTarget
    {
        OtherMountRoot,
        MissingFolder,
    }
}
