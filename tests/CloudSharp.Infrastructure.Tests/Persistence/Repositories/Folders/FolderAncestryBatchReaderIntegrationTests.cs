using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Domain.DirectoryEntries;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Folders;

/// <summary>RP-32 IFolderAncestryBatchReader.ReadAsync의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Category("Integration")]
[Category("FolderRepositoryContract")]
[NonParallelizable]
[Explicit]
public sealed class FolderAncestryBatchReaderIntegrationTests
{
    private FolderRepositoryTestDatabase? database;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        database = new FolderRepositoryTestDatabase("cloudsharp_folder_ancestry_batch_tests");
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
    public async Task ReadAsync_RP_32_DB_01_WithMixedFolders_ShouldReturnSpaceChainsWithSingleQuery()
    {
        var mountId = database!.MountId;
        var root = await database.InsertFolderAsync(mountId, null, "R");
        var parent = await database.InsertFolderAsync(mountId, root.Id, "P");
        var firstChild = await database.InsertFolderAsync(mountId, parent.Id, "C1");
        var secondChild = await database.InsertFolderAsync(
            mountId, parent.Id, "C2", status: ContentLifecycleStatus.Trashed);
        var otherMountRoot = await database.InsertFolderAsync(database.OtherMountId, null, "R2");
        var otherSpaceFolder = await database.InsertFolderAsync(database.ForeignMountId, null, "X");
        var missingFolderId = otherSpaceFolder.Id + 1000;
        await using var sql = await database.OpenConnectionAsync();
        await using var scope = database.CreateScope();
        using var recorder = new NpgsqlCommandRecorder();

        var chains = FolderRepositoryAssertions.RequireSuccess(await scope.AncestryBatch.ReadAsync(
            FolderRepositoryTestDatabase.SpaceId,
            [firstChild.Id, secondChild.Id, otherMountRoot.Id, otherSpaceFolder.Id, missingFolderId]));

        Assert.Multiple(() =>
        {
            Assert.That(recorder.Queries, Has.Count.EqualTo(1));
            Assert.That(chains.Keys, Is.EquivalentTo(new[] { firstChild.Id, secondChild.Id, otherMountRoot.Id }));
        });
        AssertChain(chains[firstChild.Id], (firstChild, "C1"), (parent, "P"), (root, "R"));
        AssertChain(chains[secondChild.Id], (secondChild, "C2"), (parent, "P"), (root, "R"));
        AssertChain(chains[otherMountRoot.Id], (otherMountRoot, "R2"));

        var rows = await FolderRepositoryAssertions.ReadEntriesAsync(sql, chains.Values.SelectMany(chain => chain).Select(ancestor => ancestor.Id));
        foreach (var ancestor in chains.Values.SelectMany(chain => chain))
        {
            var row = rows.Single(candidate => candidate.Id == ancestor.Id);
            Assert.Multiple(() =>
            {
                Assert.That(ancestor.PublicId, Is.EqualTo(row.PublicId));
                Assert.That(ancestor.Name, Is.EqualTo(row.Name));
                Assert.That(FolderRepositoryTestDatabase.ToLabel(ancestor.Status), Is.EqualTo(row.LifecycleStatus));
            });
        }
    }

    [TestCase(BrokenChainShape.Cycle)]
    [TestCase(BrokenChainShape.HundredAndOne)]
    public async Task ReadAsync_RP_32_DB_02_WithOneBrokenChain_ShouldThrowInvalidOperationException(BrokenChainShape shape)
    {
        var normalChain = await database!.InsertFolderChainAsync(database.MountId, null, 2);
        var brokenFolderId = await database.InsertBrokenChainAsync(shape, database.OtherMountId);
        await using var scope = database.CreateScope();
        using var timeLimit = new CancellationTokenSource(FolderRepositoryTestDatabase.Timeout);

        // 정상 사슬과 비정상 사슬을 같은 호출에 넘기고 조회 제한 시간 안에 끝나야 한다.
        var thrown = Assert.ThrowsAsync<InvalidOperationException>(
            () => scope.AncestryBatch.ReadAsync(
                    FolderRepositoryTestDatabase.SpaceId, [normalChain[^1].Id, brokenFolderId], timeLimit.Token)
                .WaitAsync(FolderRepositoryTestDatabase.Timeout));

        Assert.That(thrown, Is.Not.Null);
    }

    [Test]
    public async Task ReadAsync_RP_32_DB_03_WithEmptyFolderIds_ShouldReturnSuccessEmptyDictionary()
    {
        await database!.InsertFolderAsync(database.MountId, null, "Readable folder");
        await using var scope = database.CreateScope();

        var chains = FolderRepositoryAssertions.RequireSuccess(
            await scope.AncestryBatch.ReadAsync(FolderRepositoryTestDatabase.SpaceId, []));

        Assert.That(chains, Is.Empty);
    }

    /// <summary>사슬이 요청한 폴더부터 최상위까지 주어진 순서와 표시 이름으로 이어지는지 확인한다.</summary>
    private static void AssertChain(
        IReadOnlyList<FolderAncestor> chain,
        params (SeededEntry Seeded, string Name)[] expected)
    {
        Assert.That(chain, Has.Count.EqualTo(expected.Length));
        for (var index = 0; index < expected.Length; index++)
        {
            Assert.Multiple(() =>
            {
                Assert.That(chain[index].Id, Is.EqualTo(expected[index].Seeded.Id));
                Assert.That(chain[index].PublicId, Is.EqualTo(expected[index].Seeded.PublicId));
                Assert.That(chain[index].Name, Is.EqualTo(expected[index].Name));
            });
        }
    }
}
