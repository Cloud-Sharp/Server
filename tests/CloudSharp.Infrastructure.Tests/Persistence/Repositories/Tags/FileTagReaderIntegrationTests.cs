using CloudSharp.Core.Domain.Tags;
using Dapper;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Tags;

/// <summary>RP-54 IFileTagReader.ReadActiveAsync의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Explicit]
[Category("Integration")]
[Category("TagRepositoryContract")]
[NonParallelizable]
public sealed class FileTagReaderIntegrationTests
{
    private FolderRepositoryTestDatabase? database;
    private TagRepositoryTestData? data;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        TagRepositoryContractGate.EnsureEnabled();
        database = new FolderRepositoryTestDatabase("cloudsharp_file_tag_reader_tests");
        await database.StartAsync();
        data = new TagRepositoryTestData(database);
    }

    [SetUp]
    public async Task SetUp() => await database!.ResetAsync();

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        if (database is not null)
        {
            await database.DisposeAsync();
        }
    }

    [Test]
    public async Task ReadActiveAsync_RP_54_DB_01_WithMixedLinks_ShouldReturnOnlyFileLiveLinksWithoutTagFiltering()
    {
        var userTag = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "User tag");
        var autoTag = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId, "auto tag", createdByUserId: null, autoTagKey: TagRepositoryTestData.ImageKey);
        var file = await database!.InsertFileAsync(database.MountId, null, "File");
        var sameMountFile = await database.InsertFileAsync(database.MountId, null, "Same mount file");
        var otherMountFile = await database.InsertFileAsync(database.OtherMountId, null, "Other mount file");
        var historical = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            file.Id,
            userTag.Id,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            deletedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(1));
        var userLink = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            file.Id,
            userTag.Id,
            createdByUserId: FolderRepositoryTestDatabase.UserId,
            createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(2));
        var autoLink = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            file.Id,
            autoTag.Id,
            createdByUserId: null,
            createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(3));
        await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            sameMountFile.Id,
            userTag.Id,
            createdByUserId: FolderRepositoryTestDatabase.OtherUserId);
        await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.OtherMountId,
            otherMountFile.Id,
            userTag.Id,
            createdByUserId: FolderRepositoryTestDatabase.UserId);
        await using var sql = await database.OpenConnectionAsync();
        var rows = await data.ReadFileTagsAsync(sql, file.Id);
        await using var scope = database.CreateScope();
        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);

        var links = FolderRepositoryAssertions.RequireSuccess(await scope.FileTags.ReadActiveAsync(file.Id));

        Assert.Multiple(() =>
        {
            Assert.That(links, Has.Count.EqualTo(2));
            Assert.That(links.Select(link => link.TagId), Is.EquivalentTo(new[] { userTag.Id, autoTag.Id }));
            Assert.That(links.Any(link => link.Id == historical.Id), Is.False);
            Assert.That(links.Single(link => link.TagId == userTag.Id).CreatedByUserId, Is.EqualTo(FolderRepositoryTestDatabase.UserId));
            Assert.That(links.Single(link => link.TagId == autoTag.Id).CreatedByUserId, Is.Null);
            Assert.That(links.All(link => link.DeletedAt is null), Is.True);
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });
        foreach (var link in links)
        {
            var row = rows.Single(candidate => candidate.Id == link.Id);
            TagRepositoryTestData.AssertFileTagMatchesRow(link, row);
        }
    }

    [Test]
    public async Task ReadActiveAsync_RP_54_DB_02_WithRemovedOrUnknownFile_ShouldReturnSuccessEmptyList()
    {
        var tag = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "Tag");
        var removedOnlyFile = await database!.InsertFileAsync(database.MountId, null, "Removed only");
        var noHistoryFile = await database.InsertFileAsync(database.MountId, null, "No history");
        await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            removedOnlyFile.Id,
            tag.Id,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            deletedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(1));
        var missingId = Math.Max(removedOnlyFile.Id, noHistoryFile.Id) + 1000;
        await using var scope = database.CreateScope();

        foreach (var fileId in new[] { removedOnlyFile.Id, noHistoryFile.Id, missingId })
        {
            var result = await scope.FileTags.ReadActiveAsync(fileId);
            Assert.Multiple(() =>
            {
                FolderRepositoryAssertions.AssertSuccess(result);
                Assert.That(result.Value, Is.Empty, fileId.ToString());
            });
        }
    }

    [Test]
    public async Task ReadActiveAsync_RP_54_DB_03_WithUnregisteredRemoval_ShouldReturnIndependentSnapshots()
    {
        var tag = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "Tag");
        var file = await database!.InsertFileAsync(database.MountId, null, "File");
        var seeded = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            file.Id,
            tag.Id,
            createdAt: FolderRepositoryTestDatabase.CreatedAt);
        await using var scope = database.CreateScope();

        var first = FolderRepositoryAssertions.RequireSuccess(await scope.FileTags.ReadActiveAsync(file.Id));
        Assert.That(first, Has.Count.EqualTo(1));
        var snapshot = first[0];
        var removeAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        FolderRepositoryAssertions.AssertSuccess(snapshot.Remove(removeAt));

        var second = FolderRepositoryAssertions.RequireSuccess(await scope.FileTags.ReadActiveAsync(file.Id));
        Assert.Multiple(() =>
        {
            Assert.That(second, Has.Count.EqualTo(1));
            Assert.That(second[0].DeletedAt, Is.Null);
            Assert.That(second[0], Is.Not.SameAs(snapshot));
            Assert.That(snapshot.DeletedAt, Is.EqualTo(removeAt));
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });

        var removedAt = FolderRepositoryTestDatabase.CreatedAt.AddMinutes(30);
        await using (var competitor = await database.OpenConnectionAsync())
        {
            await competitor.ExecuteAsync(
                "UPDATE file_tags SET deleted_at = @DeletedAt WHERE id = @Id",
                new { Id = seeded.Id, DeletedAt = removedAt });
        }

        var third = FolderRepositoryAssertions.RequireSuccess(await scope.FileTags.ReadActiveAsync(file.Id));
        Assert.Multiple(() =>
        {
            Assert.That(third, Is.Empty);
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });
    }

    [Test]
    public async Task ReadActiveAsync_RP_54_DB_04_WithDeletedTagButLiveLink_ShouldStillReturnLinkAndRollBackCleanly()
    {
        var tag = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Tag",
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        var file = await database!.InsertFileAsync(database.MountId, null, "File");
        var link = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            file.Id,
            tag.Id,
            createdAt: FolderRepositoryTestDatabase.CreatedAt);
        var changedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        await using var scope = database.CreateScope();
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();
        await scope.ExecuteSqlAsync("""
            UPDATE tags
            SET status = 'DELETED'::tag_status_t, deleted_at = @ChangedAt,
                updated_at = @ChangedAt, version = version + 1
            WHERE id = @Id
            """, new { Id = tag.Id, ChangedAt = changedAt });

        var links = FolderRepositoryAssertions.RequireSuccess(await scope.FileTags.ReadActiveAsync(file.Id));

        Assert.Multiple(() =>
        {
            Assert.That(links, Has.Count.EqualTo(1));
            Assert.That(links[0].Id, Is.EqualTo(link.Id));
            Assert.That(links[0].TagId, Is.EqualTo(tag.Id));
            Assert.That(links[0].DeletedAt, Is.Null);
        });
        await transaction.RollbackAsync();

        await using var sql = await database.OpenConnectionAsync();
        var tagRow = await data.ReadTagAsync(sql, tag.Id);
        var linkRow = await data.ReadFileTagAsync(sql, link.Id);
        Assert.Multiple(() =>
        {
            Assert.That(tagRow.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Active)));
            Assert.That(tagRow.DeletedAt, Is.Null);
            Assert.That(linkRow.DeletedAt, Is.Null);
        });
    }
}
