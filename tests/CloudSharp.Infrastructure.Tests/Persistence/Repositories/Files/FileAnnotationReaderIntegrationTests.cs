using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Infrastructure.Tests.Persistence.Repositories.Tags;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Files;

[TestFixture]
[Explicit]
[Category("Integration")]
[Category("FileRepositoryContract")]
[NonParallelizable]
public sealed class FileAnnotationReaderIntegrationTests
{
    private FolderRepositoryTestDatabase? database;
    private TagRepositoryTestData? data;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        FileRepositoryContractGate.EnsureEnabled();
        database = new FolderRepositoryTestDatabase("cloudsharp_file_annotation_tests");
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
    public async Task ReadAsync_RP_38_DB_01_WithoutAnalysisOrTags_ShouldOmitIdsOrReturnEmptySnapshots()
    {
        var first = await database!.InsertFileAsync(database.MountId, null, "First");
        var second = await database.InsertFileAsync(database.MountId, null, "Second");
        var missingId = Math.Max(first.Id, second.Id) + 1000;
        await using var scope = database.CreateScope();

        var result = await scope.FileAnnotations.ReadAsync([first.Id, second.Id, missingId]);

        var snapshots = FolderRepositoryAssertions.RequireSuccess(result);
        Assert.That(snapshots.ContainsKey(missingId), Is.False);
        foreach (var id in new[] { first.Id, second.Id })
        {
            if (!snapshots.TryGetValue(id, out var snapshot))
            {
                continue;
            }

            Assert.Multiple(() =>
            {
                Assert.That(snapshot.LatestMetadataStatus, Is.Null);
                Assert.That(snapshot.AppliedMetadata, Is.Null);
                Assert.That(snapshot.HasAppliedThumbnail, Is.False);
                Assert.That(snapshot.Tags, Is.Empty);
            });
        }
    }

    [Test]
    public async Task ReadAsync_RP_38_DB_04_WithMixedConnections_ShouldReturnOnlyRequestedActiveTags()
    {
        var first = await database!.InsertFileAsync(database.MountId, null, "First");
        var second = await database.InsertFileAsync(database.MountId, null, "Second");
        var unrequested = await database.InsertFileAsync(database.MountId, null, "Unrequested");
        var active = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Active tag",
            color: "#aB12Cd");
        var removed = await data.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "Removed tag");
        var deletedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        var deleted = await data.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Deleted tag",
            status: TagStatus.Deleted,
            deletedAt: deletedAt,
            updatedAt: deletedAt);
        var automatic = await data.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Automatic tag",
            normalizedName: "AUTOMATIC TAG",
            color: "#12AbCd",
            createdByUserId: null,
            autoTagKey: TagRepositoryTestData.ImageKey);
        var unrequestedTag = await data.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "Other file tag");
        await data.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId, database.MountId, first.Id, active.Id);
        await data.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            first.Id,
            removed.Id,
            deletedAt: deletedAt);
        await data.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId, database.MountId, first.Id, deleted.Id);
        await data.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            second.Id,
            automatic.Id,
            createdByUserId: null);
        await data.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId, database.MountId, unrequested.Id, unrequestedTag.Id);
        var missingId = Math.Max(first.Id, Math.Max(second.Id, unrequested.Id)) + 1000;
        await using var scope = database.CreateScope();

        var result = await scope.FileAnnotations.ReadAsync([first.Id, second.Id, missingId]);

        var snapshots = FolderRepositoryAssertions.RequireSuccess(result);
        Assert.That(snapshots.Keys, Is.EquivalentTo(new[] { first.Id, second.Id }));
        var firstSnapshot = snapshots[first.Id];
        var secondSnapshot = snapshots[second.Id];
        Assert.Multiple(() =>
        {
            Assert.That(firstSnapshot.Tags, Has.Count.EqualTo(1));
            Assert.That(secondSnapshot.Tags, Has.Count.EqualTo(1));
            Assert.That(firstSnapshot.LatestMetadataStatus, Is.Null);
            Assert.That(firstSnapshot.AppliedMetadata, Is.Null);
            Assert.That(firstSnapshot.HasAppliedThumbnail, Is.False);
            Assert.That(secondSnapshot.LatestMetadataStatus, Is.Null);
            Assert.That(secondSnapshot.AppliedMetadata, Is.Null);
            Assert.That(secondSnapshot.HasAppliedThumbnail, Is.False);
        });
        Assert.Multiple(() =>
        {
            Assert.That(firstSnapshot.Tags[0], Is.EqualTo(new FileTagReadSnapshot(
                active.PublicId, active.Name, active.NormalizedName, active.Color)));
            Assert.That(secondSnapshot.Tags[0], Is.EqualTo(new FileTagReadSnapshot(
                automatic.PublicId, automatic.Name, automatic.NormalizedName, automatic.Color)));
        });
    }

    [Test]
    public async Task ReadAsync_RP_38_DB_06_WithReplacementInTransaction_ShouldHonorVisibilityBoundaries()
    {
        var file = await database!.InsertFileAsync(database.MountId, null, "File");
        var firstTag = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "First tag");
        var secondTag = await data.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "Second tag");
        var firstLink = await data.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId, database.MountId, file.Id, firstTag.Id);
        var changedAt = FolderRepositoryTestDatabase.UpdatedAt.AddHours(1);
        await using var writerScope = database.CreateScope();
        await using var transaction = await writerScope.Context.Database.BeginTransactionAsync();
        await using var readerScope = database.CreateScope();
        var removedLink = firstLink.ToDomain();
        FolderRepositoryAssertions.AssertSuccess(removedLink.Remove(changedAt));
        FolderRepositoryAssertions.AssertSuccess(await writerScope.FileTagWriter.UpdateAsync(removedLink));
        var addedLink = FileTag.Reconstitute(
            0,
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            file.Id,
            secondTag.Id,
            createdByUserId: null,
            createdAt: changedAt,
            deletedAt: null);
        FolderRepositoryAssertions.AssertSuccess(await writerScope.FileTagWriter.AddAsync(addedLink));
        FolderRepositoryAssertions.AssertSuccess(await writerScope.UnitOfWork.SaveChangesAsync());

        var beforeCommitInside = FolderRepositoryAssertions.RequireSuccess(
            await writerScope.FileAnnotations.ReadAsync([file.Id]));
        var beforeCommitOutside = FolderRepositoryAssertions.RequireSuccess(
            await readerScope.FileAnnotations.ReadAsync([file.Id]));

        Assert.Multiple(() =>
        {
            Assert.That(beforeCommitInside[file.Id].Tags.Single(), Is.EqualTo(new FileTagReadSnapshot(
                secondTag.PublicId, secondTag.Name, secondTag.NormalizedName, secondTag.Color)));
            Assert.That(beforeCommitOutside[file.Id].Tags.Single(), Is.EqualTo(new FileTagReadSnapshot(
                firstTag.PublicId, firstTag.Name, firstTag.NormalizedName, firstTag.Color)));
        });

        await transaction.CommitAsync();

        var afterCommitOutside = FolderRepositoryAssertions.RequireSuccess(
            await readerScope.FileAnnotations.ReadAsync([file.Id]));
        await using var sql = await database.OpenConnectionAsync();
        var storedLinks = await data.ReadFileTagsAsync(sql, file.Id);
        var storedFirst = storedLinks.Single(link => link.Id == firstLink.Id);
        var storedSecond = storedLinks.Single(link => link.TagId == secondTag.Id);
        Assert.Multiple(() =>
        {
            Assert.That(afterCommitOutside[file.Id].Tags.Single(), Is.EqualTo(new FileTagReadSnapshot(
                secondTag.PublicId, secondTag.Name, secondTag.NormalizedName, secondTag.Color)));
            Assert.That(storedFirst.DeletedAt, Is.EqualTo(changedAt));
            Assert.That(storedSecond.DeletedAt, Is.Null);
            Assert.That(storedSecond.CreatedByUserId, Is.Null);
            Assert.That(storedSecond.CreatedAt, Is.EqualTo(changedAt));
        });
    }

    [Test]
    public async Task ReadAsync_WithMoreTaggedFiles_ShouldKeepSqlStatementCountConstant()
    {
        var files = new SeededEntry[5];
        var tags = new SeededTag[5];
        for (var index = 0; index < files.Length; index++)
        {
            files[index] = await database!.InsertFileAsync(database.MountId, null, $"File {index}");
            tags[index] = await data!.InsertTagAsync(
                FolderRepositoryTestDatabase.SpaceId,
                $"Tag {index}",
                color: index % 2 == 0 ? "#111111" : "#22aBcD");
            await data.InsertFileTagAsync(
                FolderRepositoryTestDatabase.SpaceId,
                database.MountId,
                files[index].Id,
                tags[index].Id,
                createdByUserId: index % 2 == 0 ? FolderRepositoryTestDatabase.UserId : null);
        }

        await using var scope = database!.CreateScope();
        using var recorder = new NpgsqlCommandRecorder();
        var singleResult = await scope.FileAnnotations.ReadAsync([files[0].Id]);
        var singleStatementCount = recorder.Statements.Count;
        recorder.Clear();
        var manyResult = await scope.FileAnnotations.ReadAsync(files.Select(file => file.Id).ToArray());
        var manyStatementCount = recorder.Statements.Count;

        var single = FolderRepositoryAssertions.RequireSuccess(singleResult);
        var many = FolderRepositoryAssertions.RequireSuccess(manyResult);
        Assert.Multiple(() =>
        {
            Assert.That(singleStatementCount, Is.EqualTo(1));
            Assert.That(manyStatementCount, Is.EqualTo(singleStatementCount));
            Assert.That(single.Keys, Is.EqualTo(new[] { files[0].Id }));
            Assert.That(many.Keys, Is.EquivalentTo(files.Select(file => file.Id)));
        });
        foreach (var (file, tag) in files.Zip(tags))
        {
            Assert.That(many[file.Id].Tags.Single(), Is.EqualTo(new FileTagReadSnapshot(
                tag.PublicId, tag.Name, tag.NormalizedName, tag.Color)));
        }
    }
}
