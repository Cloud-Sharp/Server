using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Core.UseCases.Trash;
using Dapper;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;
using static CloudSharp.Infrastructure.Tests.Persistence.Repositories.FolderRepositoryAssertions;
using static CloudSharp.Infrastructure.Tests.Persistence.Repositories.FolderRepositoryTestDatabase;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Trash;

/// <summary>RP-69~71 ITrashOperationReader의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class TrashOperationReaderIntegrationTests
{
    private readonly FolderRepositoryTestDatabase database = new("cloudsharp_trash_operation_reader");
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
    [Property("CaseId", "RP-69-DB-01")]
    public async Task ReadAsync_ShouldRestoreStateTargetAndEventReferences()
    {
        var folder = await database.InsertFolderAsync(database.MountId, null, "root");
        var stored = await data.InsertOperationAsync(TrashOperationType.Purge, folder,
            TrashOperationStatus.Processing, cursorJson: "\"opaque position\"");
        var automatic = await data.InsertOperationAsync(TrashOperationType.Trash, folder, requestedByUserId: null);
        await using var sql = await database.OpenConnectionAsync();
        var ids = await sql.QuerySingleAsync<(Guid Space, Guid Mount, Guid User)>("""
            SELECT s.public_id, m.public_id, u.public_id FROM mounts m
            JOIN spaces s ON s.id = m.space_id CROSS JOIN users u WHERE m.id = @MountId AND u.id = @UserId
            """, new { database.MountId, UserId });
        await using var scope = database.CreateScope();

        var operation = RequireSuccess(await scope.TrashReader.ReadAsync(stored.PublicId))!;
        var unattended = RequireSuccess(await scope.TrashReader.ReadAsync(automatic.PublicId))!;
        var missing = RequireSuccess(await scope.TrashReader.ReadAsync(Guid.CreateVersion7()));

        Assert.Multiple(() =>
        {
            Assert.That(operation.Id, Is.EqualTo(stored.Id));
            Assert.That(operation.Target, Is.EqualTo(new TrashTarget(ContentEntryType.Folder, folder.PublicId!.Value)));
            Assert.That(operation.TargetEntryId, Is.EqualTo(folder.Id));
            Assert.That(operation.Status, Is.EqualTo(TrashOperationStatus.Processing));
            Assert.That(operation.WorkerId, Is.EqualTo("trash-worker"));
            Assert.That(operation.LeaseExpiresAt, Is.EqualTo(UpdatedAt.AddMinutes(1)));
            Assert.That(operation.Cursor, Is.EqualTo("opaque position"));
            Assert.That(operation.Location.SpacePublicId, Is.EqualTo(ids.Space));
            Assert.That(operation.Location.MountPublicId, Is.EqualTo(ids.Mount));
            Assert.That(operation.RequesterPublicId, Is.EqualTo(ids.User));
            Assert.That(unattended.RequestedByUserId, Is.Null);
            Assert.That(unattended.RequesterPublicId, Is.Null);
            Assert.That(missing, Is.Null);
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });
    }

    [TestCase(TrashOperationStatus.Pending)]
    [TestCase(TrashOperationStatus.Processing)]
    [TestCase(TrashOperationStatus.Failed)]
    [Property("CaseId", "RP-70-DB-01")]
    public async Task HasEarlierUnfinishedDescendantAsync_ShouldFindAnEarlierUnfinishedOperationAtAnyDepth(
        TrashOperationStatus status)
    {
        var root = await database.InsertFolderAsync(database.MountId, null, "root");
        var middle = await database.InsertFolderAsync(database.MountId, root.Id, "middle");
        var deepest = await database.InsertFolderAsync(database.MountId, middle.Id, "deepest");
        var file = await database.InsertFileAsync(database.MountId, deepest.Id, "deep.txt");
        await data.InsertOperationAsync(TrashOperationType.Trash, file, status);
        var operation = await data.InsertOperationAsync(TrashOperationType.Trash, root);

        Assert.That(await HasEarlierAsync(operation), Is.True);
    }

    [Test]
    [Property("CaseId", "RP-70-DB-02")]
    public async Task HasEarlierUnfinishedDescendantAsync_ShouldIgnoreOperationsThatCannotOverlap()
    {
        var root = await database.InsertFolderAsync(database.MountId, null, "root");
        var child = await database.InsertFolderAsync(database.MountId, root.Id, "child");
        var file = await database.InsertFileAsync(database.MountId, child.Id, "file.txt");
        var sibling = await database.InsertFolderAsync(database.MountId, null, "sibling");
        var other = await database.InsertFolderAsync(database.OtherMountId, null, "other mount");
        await data.InsertOperationAsync(TrashOperationType.Trash, child, TrashOperationStatus.Completed);
        await data.InsertOperationAsync(TrashOperationType.Trash, sibling);
        await data.InsertOperationAsync(TrashOperationType.Trash, other);
        await data.InsertOperationAsync(TrashOperationType.Restore, root, TrashOperationStatus.Failed);
        var rootOperation = await data.InsertOperationAsync(TrashOperationType.Trash, root);
        var fileOperation = await data.InsertOperationAsync(TrashOperationType.Trash, file);

        Assert.That(await HasEarlierAsync(rootOperation), Is.False, "Finished, sibling, own and later operations do not block.");
        Assert.That(await HasEarlierAsync(fileOperation), Is.False, "A file has no descendants.");
    }

    [Test]
    [Property("CaseId", "RP-71-DB-01")]
    public async Task ReadWaitingOnAsync_ShouldReturnOnlyLaterPendingOperationsThatContainTheRoot()
    {
        var top = await database.InsertFolderAsync(database.MountId, null, "top");
        var middle = await database.InsertFolderAsync(database.MountId, top.Id, "middle");
        var root = await database.InsertFolderAsync(database.MountId, middle.Id, "root");
        var child = await database.InsertFolderAsync(database.MountId, root.Id, "child");
        var sibling = await database.InsertFolderAsync(database.MountId, top.Id, "sibling");
        await data.InsertOperationAsync(TrashOperationType.Restore, top);
        var finishing = await data.InsertOperationAsync(TrashOperationType.Trash, root, TrashOperationStatus.Processing);
        var first = await data.InsertOperationAsync(TrashOperationType.Trash, middle);
        var second = await data.InsertOperationAsync(TrashOperationType.Trash, top);
        await data.InsertOperationAsync(TrashOperationType.Purge, top, TrashOperationStatus.Failed);
        await data.InsertOperationAsync(TrashOperationType.Trash, child);
        await data.InsertOperationAsync(TrashOperationType.Trash, sibling);
        await using var scope = database.CreateScope();
        var operation = RequireSuccess(await scope.TrashReader.ReadAsync(finishing.PublicId))!;

        Assert.Throws<InvalidOperationException>(() => scope.TrashReader.ReadWaitingOnAsync(operation));
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();
        var waiting = RequireSuccess(await scope.TrashReader.ReadWaitingOnAsync(operation));

        Assert.That(waiting.Select(item => item.PublicId), Is.EqualTo(new[] { first.PublicId, second.PublicId }));
        Assert.That(waiting.Select(item => item.Target.PublicId),
            Is.EqualTo(new[] { middle.PublicId!.Value, top.PublicId!.Value }));
        await using var observer = await database.OpenConnectionAsync();
        var unlocked = await observer.QueryAsync<long>(
            "SELECT id FROM trash_operations WHERE id = ANY(@Ids) FOR NO KEY UPDATE SKIP LOCKED",
            new { Ids = new[] { first.Id, second.Id, finishing.Id } });
        Assert.That(unlocked, Is.EqualTo(new[] { finishing.Id }));
    }

    private async Task<bool> HasEarlierAsync(SeededOperation seeded)
    {
        await using var scope = database.CreateScope();
        var operation = RequireSuccess(await scope.TrashReader.ReadAsync(seeded.PublicId))!;
        return RequireSuccess(await scope.TrashReader.HasEarlierUnfinishedDescendantAsync(operation));
    }
}
