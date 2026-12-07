using CloudSharp.Core.Domain.DirectoryEntries;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Folders;

/// <summary>RP-31 IFolderAncestryReader.ReadAsync의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Category("Integration")]
[Category("FolderRepositoryContract")]
[NonParallelizable]
[Explicit]
public sealed class FolderAncestryReaderIntegrationTests
{
    private FolderRepositoryTestDatabase? database;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        database = new FolderRepositoryTestDatabase("cloudsharp_folder_ancestry_tests");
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

    [Test]
    public async Task ReadAsync_RP_31_DB_01_WithHundredLevelTree_ShouldReturnOrderedAncestorsWithSingleQuery()
    {
        var mountId = database!.MountId;
        // R99와 R100은 TRASHED다.
        var chain = await database.InsertFolderChainAsync(
            mountId, null, 100, level => level >= 99 ? ContentLifecycleStatus.Trashed : ContentLifecycleStatus.Active);
        await using var sql = await database.OpenConnectionAsync();
        await using var scope = database.CreateScope();
        using var recorder = new NpgsqlCommandRecorder();

        var ancestors = FolderRepositoryAssertions.RequireSuccess(await scope.Ancestry.ReadAsync(mountId, chain[^1].Id));

        Assert.Multiple(() =>
        {
            Assert.That(recorder.Queries, Has.Count.EqualTo(1));
            Assert.That(ancestors, Has.Count.EqualTo(100));
        });
        var rows = await FolderRepositoryAssertions.ReadEntriesAsync(sql, chain.Select(entry => entry.Id));
        for (var index = 0; index < ancestors.Count; index++)
        {
            var expected = chain[^(index + 1)];
            var row = rows.Single(candidate => candidate.Id == expected.Id);
            var ancestor = ancestors[index];
            Assert.Multiple(() =>
            {
                Assert.That(ancestor.Id, Is.EqualTo(expected.Id));
                Assert.That(ancestor.PublicId, Is.EqualTo(expected.PublicId));
                Assert.That(ancestor.Name, Is.EqualTo(row.Name));
                Assert.That(FolderRepositoryTestDatabase.ToLabel(ancestor.Status), Is.EqualTo(row.LifecycleStatus));
            });
        }

        Assert.Multiple(() =>
        {
            Assert.That(ancestors[0].Status, Is.EqualTo(ContentLifecycleStatus.Trashed));
            Assert.That(ancestors[1].Status, Is.EqualTo(ContentLifecycleStatus.Trashed));
            Assert.That(ancestors[99].Status, Is.EqualTo(ContentLifecycleStatus.Active));
        });
    }

    [Test]
    public async Task ReadAsync_RP_31_DB_02_WithFolderOutsideMountOrMissingFolder_ShouldReturnSuccessEmptyList()
    {
        var mountId = database!.MountId;
        var foreignFolder = await database.InsertFolderAsync(database.OtherMountId, null, "Folder in other mount");
        await using var scope = database.CreateScope();

        var results = new[]
        {
            await scope.Ancestry.ReadAsync(mountId, foreignFolder.Id),
            await scope.Ancestry.ReadAsync(mountId, foreignFolder.Id + 1000),
        };

        Assert.That(results, Has.Length.EqualTo(2));
        foreach (var result in results)
        {
            Assert.Multiple(() =>
            {
                FolderRepositoryAssertions.AssertSuccess(result);
                Assert.That(result.Value, Is.Empty);
            });
        }
    }

    [TestCase(BrokenChainShape.Cycle)]
    [TestCase(BrokenChainShape.HundredAndOne)]
    public async Task ReadAsync_RP_31_DB_03_WithBrokenChain_ShouldThrowInvalidOperationException(BrokenChainShape shape)
    {
        var mountId = database!.MountId;
        var brokenFolderId = await database.InsertBrokenChainAsync(shape, mountId);
        await using var scope = database.CreateScope();
        using var timeLimit = new CancellationTokenSource(FolderRepositoryTestDatabase.Timeout);

        // 조회 제한 시간 안에 끝나야 하므로 시간 상한도 둔다.
        var thrown = Assert.ThrowsAsync<InvalidOperationException>(
            () => scope.Ancestry.ReadAsync(mountId, brokenFolderId, timeLimit.Token)
                .WaitAsync(FolderRepositoryTestDatabase.Timeout));

        Assert.That(thrown, Is.Not.Null);
    }
}
