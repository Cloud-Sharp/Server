using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Infrastructure.Persistence.Repositories.Trash;
using NUnit.Framework;
using static CloudSharp.Infrastructure.Tests.Persistence.Repositories.FolderRepositoryAssertions;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Trash;

/// <summary>RP-72 ITrashTreeReader의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class TrashTreeReaderIntegrationTests
{
    private readonly FolderRepositoryTestDatabase database = new("cloudsharp_trash_tree_reader");
    private TrashRepositoryTestData data = null!;

    [OneTimeSetUp]
    public async Task StartAsync()
    {
        await database.StartAsync();
        data = new TrashRepositoryTestData(database);
    }

    [SetUp]
    public Task ResetAsync() => database.ResetAsync();

    [OneTimeTearDown]
    public async Task StopAsync() => await database.DisposeAsync();

    [Test]
    [Property("CaseId", "RP-72-DB-01")]
    public async Task ReadBatchAsync_ShouldTrashActiveEntriesBelowOpenFoldersOnly()
    {
        var tree = await SeedTreeAsync();
        var earlier = await data.InsertOperationAsync(TrashOperationType.Trash, tree.Separate, TrashOperationStatus.Completed);
        var operation = await data.InsertOperationAsync(TrashOperationType.Trash, tree.Root, TrashOperationStatus.Processing);
        await data.SetStateAsync(ContentLifecycleStatus.Trashing, operation, tree.Root);
        await data.SetStateAsync(ContentLifecycleStatus.Trashed, operation, tree.Folder);
        await data.SetStateAsync(ContentLifecycleStatus.Trashed, earlier, tree.Separate);

        var batch = await ReadAsync(operation);

        // 앞선 batch가 옮긴 폴더 아래는 이어서 읽고, 따로 휴지통에 들어간 폴더 아래로는 내려가지 않는다.
        Assert.That(Ids(batch), Is.EquivalentTo(
            new[] { tree.RootFile.Id, tree.Nested.Id, tree.FolderFile.Id, tree.NestedFile.Id }));
        Assert.That(batch.Folders.Single().Id, Is.EqualTo(tree.Nested.Id));
        Assert.That(batch.Folders.Single().Status, Is.EqualTo(ContentLifecycleStatus.Active));
        Assert.That(batch.Files.Single(file => file.Id == tree.NestedFile.Id).StorageObjectKey,
            Is.EqualTo($"files/{tree.NestedFile.PublicId:N}"));
        Assert.That(batch.NextCursor, Is.Null);
    }

    [Test]
    [Property("CaseId", "RP-72-DB-02")]
    public async Task ReadBatchAsync_ShouldRestoreOnlyEntriesOfTheRootOperation()
    {
        var tree = await SeedTreeAsync();
        var earlier = await data.InsertOperationAsync(TrashOperationType.Trash, tree.Separate, TrashOperationStatus.Completed);
        var original = await data.InsertOperationAsync(TrashOperationType.Trash, tree.Root, TrashOperationStatus.Completed);
        var operation = await data.InsertOperationAsync(TrashOperationType.Restore, tree.Root, TrashOperationStatus.Processing);
        await data.SetStateAsync(ContentLifecycleStatus.Restoring, original, tree.Root);
        await data.SetStateAsync(ContentLifecycleStatus.Trashed, original, tree.Nested, tree.NestedFile, tree.RootFile);
        await data.SetStateAsync(ContentLifecycleStatus.Trashed, earlier, tree.Separate, tree.SeparateFile);
        await data.SetStateAsync(ContentLifecycleStatus.Purged, earlier, tree.FolderFile);

        // tree.Folder는 앞선 batch가 이미 ACTIVE로 되돌렸으므로 그 아래를 이어서 읽는다.
        var batch = await ReadAsync(operation, original.Id);

        Assert.That(Ids(batch), Is.EquivalentTo(new[] { tree.RootFile.Id, tree.Nested.Id, tree.NestedFile.Id }));
        Assert.ThrowsAsync<ArgumentNullException>(() => ReadAsync(operation));
    }

    [Test]
    [Property("CaseId", "RP-72-DB-03")]
    public async Task ReadBatchAsync_ShouldPurgeFoldersOnlyAfterEverythingBelowIsPurged()
    {
        var tree = await SeedTreeAsync();
        var earlier = await data.InsertOperationAsync(TrashOperationType.Trash, tree.Separate, TrashOperationStatus.Completed);
        var operation = await data.InsertOperationAsync(TrashOperationType.Purge, tree.Root, TrashOperationStatus.Processing);
        await data.SetStateAsync(ContentLifecycleStatus.Trashed, earlier, tree.Separate, tree.SeparateFile);
        await data.SetStateAsync(ContentLifecycleStatus.Purging, operation, tree.Root, tree.Folder, tree.Nested, tree.NestedFile);
        await data.SetStateAsync(ContentLifecycleStatus.Purged, operation, tree.RootFile, tree.FolderFile);

        // 저장소 삭제가 끝나지 않은 PURGING 파일과, 다른 작업으로 들어간 하위도 대상이다.
        Assert.That(Ids(await ReadAsync(operation)),
            Is.EquivalentTo(new[] { tree.NestedFile.Id, tree.Separate.Id, tree.SeparateFile.Id }));

        await data.SetStateAsync(ContentLifecycleStatus.Purged, operation, tree.NestedFile, tree.Separate, tree.SeparateFile);
        Assert.That(Ids(await ReadAsync(operation)), Is.EqualTo(new[] { tree.Nested.Id }), "Its parent still has a live child.");

        await data.SetStateAsync(ContentLifecycleStatus.Purged, operation, tree.Nested);
        Assert.That(Ids(await ReadAsync(operation)), Is.EqualTo(new[] { tree.Folder.Id }));

        await data.SetStateAsync(ContentLifecycleStatus.Purged, operation, tree.Folder);
        Assert.That(Ids(await ReadAsync(operation)), Is.Empty, "The root is left to the completion step.");
    }

    [Test]
    [Property("CaseId", "RP-72-DB-04")]
    public async Task ReadBatchAsync_ShouldLimitEachBatchAndReturnIndependentSnapshots()
    {
        var root = await database.InsertFolderAsync(database.MountId, null, "root");
        for (var index = 0; index < 5; index++)
        {
            await database.InsertFileAsync(database.MountId, root.Id, $"file-{index}.txt");
        }

        var operation = await data.InsertOperationAsync(TrashOperationType.Trash, root, TrashOperationStatus.Processing);
        await using var scope = database.CreateScope();
        var snapshot = RequireSuccess(await scope.TrashReader.ReadAsync(operation.PublicId))!;
        var reader = new TrashTreeReader(scope.Context, batchSize: 2);

        var first = RequireSuccess(await reader.ReadBatchAsync(snapshot, null));
        var second = RequireSuccess(await reader.ReadBatchAsync(snapshot, null));

        Assert.That(first.Files, Has.Count.EqualTo(2));
        Assert.That(second.Files.Select(file => file.Id), Is.EqualTo(first.Files.Select(file => file.Id)));
        Assert.That(second.Files[0], Is.Not.SameAs(first.Files[0]));
        Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
    }

    [TestCase(TrashOperationType.Trash)]
    [TestCase(TrashOperationType.Purge)]
    [Property("CaseId", "RP-72-DB-05")]
    public async Task ReadBatchAsync_ShouldReturnNothingBelowAFileRoot(TrashOperationType type)
    {
        var file = await database.InsertFileAsync(database.MountId, null, "root.txt");
        var operation = await data.InsertOperationAsync(type, file, TrashOperationStatus.Processing);

        Assert.That(Ids(await ReadAsync(operation)), Is.Empty);
    }

    private async Task<TrashTreeBatch> ReadAsync(SeededOperation seeded, long? original = null)
    {
        await using var scope = database.CreateScope();
        var operation = RequireSuccess(await scope.TrashReader.ReadAsync(seeded.PublicId))!;
        return RequireSuccess(await scope.TrashTree.ReadBatchAsync(operation, original));
    }

    private static IEnumerable<long> Ids(TrashTreeBatch batch) =>
        batch.Folders.Select(folder => folder.Id).Concat(batch.Files.Select(file => file.Id));

    private async Task<Tree> SeedTreeAsync()
    {
        var root = await database.InsertFolderAsync(database.MountId, null, "root");
        var folder = await database.InsertFolderAsync(database.MountId, root.Id, "folder");
        var nested = await database.InsertFolderAsync(database.MountId, folder.Id, "nested");
        var separate = await database.InsertFolderAsync(database.MountId, folder.Id, "separate");
        return new Tree(root, await database.InsertFileAsync(database.MountId, root.Id, "root.txt"),
            folder, await database.InsertFileAsync(database.MountId, folder.Id, "folder.txt"),
            nested, await database.InsertFileAsync(database.MountId, nested.Id, "nested.txt"),
            separate, await database.InsertFileAsync(database.MountId, separate.Id, "separate.txt"));
    }

    private sealed record Tree(
        SeededEntry Root, SeededEntry RootFile, SeededEntry Folder, SeededEntry FolderFile,
        SeededEntry Nested, SeededEntry NestedFile, SeededEntry Separate, SeededEntry SeparateFile);
}
