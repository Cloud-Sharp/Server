using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Core.UseCases.Tags.Listings;
using Dapper;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Tags;

/// <summary>RP-53 ITagWriter.AddAsync·UpdateAsync의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Explicit]
[Category("Integration")]
[Category("TagRepositoryContract")]
[NonParallelizable]
public sealed class TagWriterIntegrationTests
{
    private FolderRepositoryTestDatabase? database;
    private TagRepositoryTestData? data;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        TagRepositoryContractGate.EnsureEnabled();
        database = new FolderRepositoryTestDatabase("cloudsharp_tag_writer_tests");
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
    public async Task AddAsync_RP_53_DB_01_WithoutActiveTransaction_ShouldPropagateExceptionWithoutRow()
    {
        var created = Tag.Create(
            FolderRepositoryTestDatabase.SpaceId,
            FolderRepositoryTestDatabase.UserId,
            "Report",
            "#aB12Cd",
            FolderRepositoryTestDatabase.CreatedAt);
        var tag = FolderRepositoryAssertions.RequireSuccess(created);
        await using var scope = database!.CreateScope();
        Assert.Multiple(() =>
        {
            Assert.That(tag.Id, Is.EqualTo(0));
            Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);
        });

        Assert.ThrowsAsync<InvalidOperationException>(() => scope.TagWriter.AddAsync(tag));

        await using var sql = await database.OpenConnectionAsync();
        Assert.That(await data!.FindTagAsync(sql, tag.PublicId), Is.Null);
    }

    [Test]
    public async Task AddAsync_RP_53_DB_02_WithinTransaction_ShouldStageThenPersistEveryField()
    {
        var existingDeleted = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Report",
            status: TagStatus.Deleted,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(1),
            deletedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(1));
        var existingForeign = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.OtherSpaceId, "Report");
        var inputTime = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        var created = Tag.Create(
            FolderRepositoryTestDatabase.SpaceId,
            FolderRepositoryTestDatabase.UserId,
            "Report",
            "#aB12Cd",
            inputTime);
        var tag = FolderRepositoryAssertions.RequireSuccess(created);
        await using var sql = await database!.OpenConnectionAsync();
        var deletedBefore = await data!.ReadTagAsync(sql, existingDeleted.Id);
        var foreignBefore = await data!.ReadTagAsync(sql, existingForeign.Id);
        await using var scope = database.CreateScope();
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();

        Assert.That(await data!.FindTagInScopeAsync(scope, tag.PublicId), Is.Null);
        FolderRepositoryAssertions.AssertSuccess(await scope.TagWriter.AddAsync(tag));
        Assert.That(await data!.FindTagInScopeAsync(scope, tag.PublicId), Is.Null);
        Assert.That(tag.Id, Is.EqualTo(0));

        FolderRepositoryAssertions.AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());

        var stagedRow = await data!.FindTagInScopeAsync(scope, tag.PublicId);
        Assert.That(stagedRow, Is.Not.Null);
        var single = FolderRepositoryAssertions.RequireSuccess(
            await scope.Tags.ReadAsync(FolderRepositoryTestDatabase.SpaceId, tag.PublicId));
        var page = FolderRepositoryAssertions.RequireSuccess(
            await scope.TagLists.ReadPageAsync(
                FolderRepositoryTestDatabase.SpaceId, null, 50, TagListSort.CreatedAt, true));
        Assert.Multiple(() =>
        {
            Assert.That(stagedRow!.Id, Is.Positive);
            Assert.That(single, Is.Not.Null);
            Assert.That(single!.Id, Is.EqualTo(stagedRow.Id));
            Assert.That(page.Items.Any(item => item.Id == stagedRow.Id && item.PublicId == tag.PublicId), Is.True);
            Assert.That(tag.Id, Is.EqualTo(0));
        });

        await using (var competitor = await database.OpenConnectionAsync())
        {
            Assert.That(await data!.FindTagAsync(competitor, tag.PublicId), Is.Null);
        }

        await transaction.CommitAsync();

        var stored = await data!.FindTagAsync(sql, tag.PublicId);
        var storedDeleted = await data!.ReadTagAsync(sql, existingDeleted.Id);
        var storedForeign = await data!.ReadTagAsync(sql, existingForeign.Id);
        Assert.That(stored, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(stored!.Id, Is.EqualTo(stagedRow.Id));
            Assert.That(stored.PublicId, Is.EqualTo(tag.PublicId));
            Assert.That(stored.SpaceId, Is.EqualTo(FolderRepositoryTestDatabase.SpaceId));
            Assert.That(stored.CreatedByUserId, Is.EqualTo(FolderRepositoryTestDatabase.UserId));
            Assert.That(stored.Name, Is.EqualTo("Report"));
            Assert.That(stored.NormalizedName, Is.EqualTo("REPORT"));
            Assert.That(stored.Color, Is.EqualTo("#aB12Cd"));
            Assert.That(stored.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Active)));
            Assert.That(stored.Version, Is.EqualTo(1));
            Assert.That(stored.CreatedAt, Is.EqualTo(inputTime));
            Assert.That(stored.UpdatedAt, Is.EqualTo(inputTime));
            Assert.That(stored.AutoTagKey, Is.Null);
            Assert.That(stored.DeletedAt, Is.Null);
            Assert.That(tag.Id, Is.EqualTo(0));
            Assert.That(storedDeleted, Is.EqualTo(deletedBefore));
            Assert.That(storedForeign, Is.EqualTo(foreignBefore));
        });
    }

    [Test]
    public async Task AddAsync_RP_53_DB_03_SystemAutoTag_ShouldReturnKeyAfterSaveAndAssignGeneratedId()
    {
        await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.OtherSpaceId,
            "image",
            createdByUserId: null,
            autoTagKey: TagRepositoryTestData.ImageKey);
        var createdAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        var created = Tag.CreateForAutoTag(
            FolderRepositoryTestDatabase.SpaceId,
            TagRepositoryTestData.ImageKey,
            "image",
            "#12AbCd",
            createdAt);
        var tag = FolderRepositoryAssertions.RequireSuccess(created);
        await using var scope = database!.CreateScope();
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();

        var before = FolderRepositoryAssertions.RequireSuccess(
            await scope.AutoTagReader.FindByKeyForShareAsync(
                FolderRepositoryTestDatabase.SpaceId, TagRepositoryTestData.ImageKey));
        Assert.That(before, Is.Null);
        FolderRepositoryAssertions.AssertSuccess(await scope.TagWriter.AddAsync(tag));
        var beforeSave = FolderRepositoryAssertions.RequireSuccess(
            await scope.AutoTagReader.FindByKeyForShareAsync(
                FolderRepositoryTestDatabase.SpaceId, TagRepositoryTestData.ImageKey));
        Assert.That(beforeSave, Is.Null);

        FolderRepositoryAssertions.AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());

        var after = FolderRepositoryAssertions.RequireSuccess(
            await scope.AutoTagReader.FindByKeyForShareAsync(
                FolderRepositoryTestDatabase.SpaceId, TagRepositoryTestData.ImageKey));
        Assert.Multiple(() =>
        {
            Assert.That(after, Is.Not.Null);
            Assert.That(after!.Id, Is.Positive);
            Assert.That(after.PublicId, Is.EqualTo(tag.PublicId));
            Assert.That(after.Status, Is.EqualTo(TagStatus.Active));
            Assert.That(after.Version, Is.EqualTo(1));
            Assert.That(after.Name, Is.EqualTo("image"));
            Assert.That(after.NormalizedName, Is.EqualTo("IMAGE"));
            Assert.That(after.AutoTagKey, Is.EqualTo(TagRepositoryTestData.ImageKey));
            Assert.That(after.CreatedByUserId, Is.Null);
            Assert.That(after.Color, Is.EqualTo("#12AbCd"));
            Assert.That(after.CreatedAt, Is.EqualTo(createdAt));
            Assert.That(after.UpdatedAt, Is.EqualTo(createdAt));
            Assert.That(tag.Id, Is.EqualTo(0));
        });

        await transaction.CommitAsync();

        await using var sql = await database.OpenConnectionAsync();
        var stored = await data!.FindTagAsync(sql, tag.PublicId);
        Assert.That(stored, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(stored!.Id, Is.EqualTo(after!.Id));
            Assert.That(stored.CreatedByUserId, Is.Null);
            Assert.That(stored.AutoTagKey, Is.EqualTo(TagRepositoryTestData.ImageKey));
            Assert.That(stored.Name, Is.EqualTo("image"));
            Assert.That(stored.NormalizedName, Is.EqualTo("IMAGE"));
            Assert.That(stored.Color, Is.EqualTo("#12AbCd"));
            Assert.That(stored.Version, Is.EqualTo(1));
            Assert.That(stored.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Active)));
            Assert.That(stored.CreatedAt, Is.EqualTo(createdAt));
            Assert.That(stored.UpdatedAt, Is.EqualTo(createdAt));
            Assert.That(stored.DeletedAt, Is.Null);
        });
    }

    [Test]
    public async Task AddAsync_RP_53_DB_04_WithConcurrentSameName_ShouldReturnTagNameConflictForLoser()
    {
        var createdAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        var first = FolderRepositoryAssertions.RequireSuccess(
            Tag.Create(FolderRepositoryTestDatabase.SpaceId, FolderRepositoryTestDatabase.UserId, "Report", "#111111", createdAt));
        var second = FolderRepositoryAssertions.RequireSuccess(
            Tag.Create(FolderRepositoryTestDatabase.SpaceId, FolderRepositoryTestDatabase.UserId, "REPORT", "#222222", createdAt));
        await using var firstScope = database!.CreateScope();
        await using var secondScope = database.CreateScope();
        await using var firstTransaction = await firstScope.Context.Database.BeginTransactionAsync();
        await using var secondTransaction = await secondScope.Context.Database.BeginTransactionAsync();

        Assert.That(
            FolderRepositoryAssertions.RequireSuccess(
                await firstScope.TagNameConflicts.ExistsAsync(FolderRepositoryTestDatabase.SpaceId, "REPORT", null)),
            Is.False);
        Assert.That(
            FolderRepositoryAssertions.RequireSuccess(
                await secondScope.TagNameConflicts.ExistsAsync(FolderRepositoryTestDatabase.SpaceId, "REPORT", null)),
            Is.False);
        FolderRepositoryAssertions.AssertSuccess(await firstScope.TagWriter.AddAsync(first));
        FolderRepositoryAssertions.AssertSuccess(await secondScope.TagWriter.AddAsync(second));

        FolderRepositoryAssertions.AssertSuccess(await firstScope.UnitOfWork.SaveChangesAsync());
        await firstTransaction.CommitAsync();
        var failed = await secondScope.UnitOfWork.SaveChangesAsync();

        FolderRepositoryAssertions.AssertErrorCode(failed, ErrorCodes.Tag.NameConflict);
        await secondTransaction.RollbackAsync();

        await using var sql = await database.OpenConnectionAsync();
        var occupying = (await sql.QueryAsync<long>("""
            SELECT id FROM tags
            WHERE space_id = @SpaceId AND normalized_name = 'REPORT'
              AND status = 'ACTIVE'::tag_status_t
            """, new { SpaceId = FolderRepositoryTestDatabase.SpaceId })).ToArray();
        var firstStored = await data!.FindTagAsync(sql, first.PublicId);
        var secondStored = await data!.FindTagAsync(sql, second.PublicId);
        Assert.Multiple(() =>
        {
            Assert.That(occupying, Has.Length.EqualTo(1));
            Assert.That(firstStored, Is.Not.Null);
            Assert.That(secondStored, Is.Null);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task AddAsync_RP_53_DB_05_WithConcurrentSameAutoTagKey_ShouldReturnConflictEvenAfterDelete(
        bool deleteWinnerBeforeLoserSaves)
    {
        var createdAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        var first = FolderRepositoryAssertions.RequireSuccess(
            Tag.CreateForAutoTag(
                FolderRepositoryTestDatabase.SpaceId, TagRepositoryTestData.ImageKey, "Image", "#111111", createdAt));
        var second = FolderRepositoryAssertions.RequireSuccess(
            Tag.CreateForAutoTag(
                FolderRepositoryTestDatabase.SpaceId, TagRepositoryTestData.ImageKey, "Photo", "#222222", createdAt));
        await using var firstScope = database!.CreateScope();
        await using var secondScope = database.CreateScope();
        await using var firstTransaction = await firstScope.Context.Database.BeginTransactionAsync();
        await using var secondTransaction = await secondScope.Context.Database.BeginTransactionAsync();
        FolderRepositoryAssertions.AssertSuccess(await firstScope.TagWriter.AddAsync(first));
        FolderRepositoryAssertions.AssertSuccess(await secondScope.TagWriter.AddAsync(second));
        FolderRepositoryAssertions.AssertSuccess(await firstScope.UnitOfWork.SaveChangesAsync());
        await firstTransaction.CommitAsync();

        if (deleteWinnerBeforeLoserSaves)
        {
            var deletedAt = createdAt.AddHours(1);
            await using (var competitor = await database.OpenConnectionAsync())
            await using (var deleteTransaction = await competitor.BeginTransactionAsync())
            {
                await competitor.ExecuteAsync("""
                    UPDATE tags
                    SET status = 'DELETED'::tag_status_t, deleted_at = @DeletedAt,
                        updated_at = @DeletedAt, version = version + 1
                    WHERE public_id = @PublicId
                    """, new { PublicId = first.PublicId, DeletedAt = deletedAt }, deleteTransaction);
                await deleteTransaction.CommitAsync();
            }
        }

        var failed = await secondScope.UnitOfWork.SaveChangesAsync();

        FolderRepositoryAssertions.AssertErrorCode(failed, ErrorCodes.Tag.AutoTagKeyConflict);
        await secondTransaction.RollbackAsync();

        await using var sql = await database.OpenConnectionAsync();
        var rows = await data!.ReadTagsAsync(sql);
        var keyed = rows.Where(row => row.SpaceId == FolderRepositoryTestDatabase.SpaceId
            && row.AutoTagKey == TagRepositoryTestData.ImageKey).ToArray();
        var secondStored = await data!.FindTagAsync(sql, second.PublicId);
        Assert.Multiple(() =>
        {
            Assert.That(keyed, Has.Length.EqualTo(1));
            Assert.That(keyed[0].PublicId, Is.EqualTo(first.PublicId));
            Assert.That(
                keyed[0].Status,
                Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(
                    deleteWinnerBeforeLoserSaves ? TagStatus.Deleted : TagStatus.Active)));
            Assert.That(secondStored, Is.Null);
        });
    }

    [Test]
    public async Task AddAsync_RP_53_DB_06_WhenExecutorFails_ShouldRollbackTagLinkAndFileVersion()
    {
        var file = await database!.InsertFileAsync(database.MountId, null, "File", version: 5);
        await using var originalRead = await database.OpenConnectionAsync();
        var originalFileState = await data!.ReadFileVersionAsync(originalRead, file.Id);
        var createdAt = FolderRepositoryTestDatabase.UpdatedAt.AddHours(1);
        Guid? createdPublicId = null;
        await using var scope = database.CreateScope();

        var executed = await scope.Executor.ExecuteAsync(async cancellationToken =>
        {
            var createdTag = FolderRepositoryAssertions.RequireSuccess(Tag.CreateForAutoTag(
                FolderRepositoryTestDatabase.SpaceId,
                TagRepositoryTestData.CodeKey,
                "code",
                "#334455",
                createdAt));
            createdPublicId = createdTag.PublicId;
            FolderRepositoryAssertions.AssertSuccess(await scope.TagWriter.AddAsync(createdTag, cancellationToken));
            FolderRepositoryAssertions.AssertSuccess(await scope.UnitOfWork.SaveChangesAsync(cancellationToken));
            var savedTag = FolderRepositoryAssertions.RequireSuccess(
                await scope.AutoTagReader.FindByKeyForShareAsync(
                    FolderRepositoryTestDatabase.SpaceId, TagRepositoryTestData.CodeKey, cancellationToken));
            Assert.That(savedTag, Is.Not.Null);
            Assert.Multiple(() =>
            {
                Assert.That(savedTag!.Id, Is.Positive);
                Assert.That(savedTag.PublicId, Is.EqualTo(createdTag.PublicId));
                Assert.That(createdTag.Id, Is.EqualTo(0));
            });

            var link = FileTag.Reconstitute(
                0,
                FolderRepositoryTestDatabase.SpaceId,
                database.MountId,
                file.Id,
                savedTag.Id,
                createdByUserId: null,
                createdAt: createdAt,
                deletedAt: null);
            FolderRepositoryAssertions.AssertSuccess(
                await scope.FileTagWriter.AddAsync(link, cancellationToken));
            var fileSnapshot = FolderRepositoryAssertions.RequireSuccess(
                await scope.FileReader.ReadAsync(database.MountId, file.PublicId!.Value, cancellationToken));
            Assert.That(fileSnapshot, Is.Not.Null);
            FolderRepositoryAssertions.AssertSuccess(fileSnapshot!.File.MarkTagsChanged(createdAt));
            FolderRepositoryAssertions.AssertSuccess(
                await scope.FileWriter.UpdateAsync(fileSnapshot.File, expectedVersion: 5, cancellationToken));
            FolderRepositoryAssertions.AssertSuccess(await scope.UnitOfWork.SaveChangesAsync(cancellationToken));

            var tagRow = await data!.FindTagInScopeAsync(scope, savedTag.PublicId, cancellationToken);
            var links = await data!.ReadFileTagsInScopeAsync(scope, file.Id, cancellationToken);
            var fileState = await data!.ReadFileVersionInScopeAsync(scope, file.Id, cancellationToken);
            Assert.Multiple(() =>
            {
                Assert.That(tagRow, Is.Not.Null);
                Assert.That(tagRow!.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Active)));
                Assert.That(tagRow.AutoTagKey, Is.EqualTo(TagRepositoryTestData.CodeKey));
                Assert.That(links, Has.Count.EqualTo(1));
                Assert.That(links[0].TagId, Is.EqualTo(savedTag.Id));
                Assert.That(links[0].CreatedByUserId, Is.Null);
                Assert.That(links[0].DeletedAt, Is.Null);
                Assert.That(fileState.Version, Is.EqualTo(6));
                Assert.That(fileState.UpdatedAt, Is.EqualTo(createdAt));
            });
            return Result.Fail("Intentional rollback");
        });

        Assert.That(executed.IsFailed, Is.True);
        await using var sql = await database.OpenConnectionAsync();
        var storedTag = createdPublicId is null ? null : await data!.FindTagAsync(sql, createdPublicId.Value);
        var keyedCount = await sql.QuerySingleAsync<long>(
            "SELECT COUNT(*) FROM tags WHERE space_id = @SpaceId AND auto_tag_key = @Key",
            new { SpaceId = FolderRepositoryTestDatabase.SpaceId, Key = TagRepositoryTestData.CodeKey });
        var linkCount = await sql.QuerySingleAsync<long>(
            "SELECT COUNT(*) FROM file_tags WHERE file_id = @FileId", new { FileId = file.Id });
        var storedFileState = await data!.ReadFileVersionAsync(sql, file.Id);
        Assert.Multiple(() =>
        {
            Assert.That(createdPublicId, Is.Not.Null);
            Assert.That(storedTag, Is.Null);
            Assert.That(keyedCount, Is.Zero);
            Assert.That(linkCount, Is.Zero);
            Assert.That(storedFileState, Is.EqualTo(originalFileState));
        });
    }

    [Test]
    public async Task UpdateAsync_RP_53_DB_07_WithoutActiveTransaction_ShouldPropagateExceptionWithoutChange()
    {
        var seeded = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Original",
            version: 5,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        var snapshot = seeded.ToDomain();
        FolderRepositoryAssertions.AssertSuccess(
            snapshot.Rename("Changed", FolderRepositoryTestDatabase.CreatedAt.AddHours(1)));
        await using var sql = await database!.OpenConnectionAsync();
        var before = await data.ReadTagAsync(sql, seeded.Id);
        await using var scope = database.CreateScope();
        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);

        Assert.ThrowsAsync<InvalidOperationException>(
            () => scope.TagWriter.UpdateAsync(snapshot, expectedVersion: 5));

        Assert.That(await data.ReadTagAsync(sql, seeded.Id), Is.EqualTo(before));
    }

    [Test]
    public async Task UpdateAsync_RP_53_DB_08_WithTwoUpdates_ShouldReuseTrackedEntityAndPreserveIdentity()
    {
        var seeded = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Original",
            color: "#111111",
            autoTagKey: TagRepositoryTestData.ImageKey,
            version: 5,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        var firstNow = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        var secondNow = firstNow.AddMinutes(10);
        await using var sql = await database!.OpenConnectionAsync();
        var beforeSaveRow = await data.ReadTagAsync(sql, seeded.Id);
        await using var scope = database.CreateScope();
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();
        Assert.That(scope.Context.Tags.Local.Any(), Is.False);

        var snapshot = FolderRepositoryAssertions.RequireSuccess(
            await scope.Tags.ReadForUpdateAsync(FolderRepositoryTestDatabase.SpaceId, [seeded.PublicId])).Single();
        FolderRepositoryAssertions.AssertSuccess(
            snapshot.UpdateNameAndColor("Renamed", "#222222", firstNow));
        FolderRepositoryAssertions.AssertSuccess(
            await scope.TagWriter.UpdateAsync(snapshot, expectedVersion: 5));
        var trackedAfterFirst = scope.Context.Tags.Local.Single();
        Assert.That(trackedAfterFirst.Id, Is.EqualTo(seeded.Id));

        var beforeSave = await data.ReadTagInScopeAsync(scope, seeded.Id);
        Assert.Multiple(() =>
        {
            Assert.That(beforeSave.Name, Is.EqualTo("Original"));
            Assert.That(beforeSave.Color, Is.EqualTo("#111111"));
            Assert.That(beforeSave.Version, Is.EqualTo(5));
        });

        FolderRepositoryAssertions.AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());

        var afterFirstSave = await data.ReadTagInScopeAsync(scope, seeded.Id);
        Assert.Multiple(() =>
        {
            Assert.That(afterFirstSave.Name, Is.EqualTo("Renamed"));
            Assert.That(afterFirstSave.NormalizedName, Is.EqualTo("RENAMED"));
            Assert.That(afterFirstSave.Color, Is.EqualTo("#222222"));
            Assert.That(afterFirstSave.Version, Is.EqualTo(6));
            Assert.That(afterFirstSave.UpdatedAt, Is.EqualTo(firstNow));
            Assert.That(afterFirstSave.Id, Is.EqualTo(beforeSaveRow.Id));
            Assert.That(afterFirstSave.PublicId, Is.EqualTo(beforeSaveRow.PublicId));
            Assert.That(afterFirstSave.CreatedByUserId, Is.EqualTo(beforeSaveRow.CreatedByUserId));
            Assert.That(afterFirstSave.CreatedAt, Is.EqualTo(beforeSaveRow.CreatedAt));
            Assert.That(afterFirstSave.AutoTagKey, Is.EqualTo(TagRepositoryTestData.ImageKey));
        });

        var reread = FolderRepositoryAssertions.RequireSuccess(
            await scope.Tags.ReadForUpdateAsync(FolderRepositoryTestDatabase.SpaceId, [seeded.PublicId])).Single();
        Assert.Multiple(() =>
        {
            Assert.That(reread.Name, Is.EqualTo("Renamed"));
            Assert.That(reread.Color, Is.EqualTo("#222222"));
            Assert.That(reread.Version, Is.EqualTo(6));
            Assert.That(reread.UpdatedAt, Is.EqualTo(firstNow));
            Assert.That(reread.AutoTagKey, Is.EqualTo(TagRepositoryTestData.ImageKey));
        });

        FolderRepositoryAssertions.AssertSuccess(
            reread.UpdateNameAndColor(null, "#333333", secondNow));
        FolderRepositoryAssertions.AssertSuccess(
            await scope.TagWriter.UpdateAsync(reread, expectedVersion: 6));
        Assert.That(scope.Context.Tags.Local.Single(), Is.SameAs(trackedAfterFirst));
        FolderRepositoryAssertions.AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());
        await transaction.CommitAsync();

        var stored = await data.ReadTagAsync(sql, seeded.Id);
        Assert.Multiple(() =>
        {
            Assert.That(stored.Name, Is.EqualTo("Renamed"));
            Assert.That(stored.NormalizedName, Is.EqualTo("RENAMED"));
            Assert.That(stored.Color, Is.EqualTo("#333333"));
            Assert.That(stored.Version, Is.EqualTo(7));
            Assert.That(stored.UpdatedAt, Is.EqualTo(secondNow));
            Assert.That(stored.Id, Is.EqualTo(beforeSaveRow.Id));
            Assert.That(stored.PublicId, Is.EqualTo(beforeSaveRow.PublicId));
            Assert.That(stored.CreatedByUserId, Is.EqualTo(beforeSaveRow.CreatedByUserId));
            Assert.That(stored.CreatedAt, Is.EqualTo(beforeSaveRow.CreatedAt));
            Assert.That(stored.AutoTagKey, Is.EqualTo(TagRepositoryTestData.ImageKey));
            Assert.That(stored.DeletedAt, Is.Null);
        });
    }

    [Test]
    public async Task UpdateAsync_RP_53_DB_09_WithStaleSnapshotAfterCompetingRename_ShouldReturnPreconditionFailed()
    {
        var seeded = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Original",
            color: "#111111",
            version: 5,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        var committedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        await using var scope = database!.CreateScope();
        var snapshot = FolderRepositoryAssertions.RequireSuccess(
            await scope.Tags.ReadAsync(FolderRepositoryTestDatabase.SpaceId, seeded.PublicId));
        Assert.That(snapshot, Is.Not.Null);
        await using (var competitor = await database.OpenConnectionAsync())
        {
            await competitor.ExecuteAsync("""
                UPDATE tags
                SET name = 'Competing', normalized_name = 'COMPETING', version = 6, updated_at = @CommittedAt
                WHERE id = @Id
                """, new { Id = seeded.Id, CommittedAt = committedAt });
        }

        FolderRepositoryAssertions.AssertSuccess(
            snapshot!.UpdateNameAndColor("First", null, committedAt.AddMinutes(1)));
        FolderRepositoryAssertions.AssertSuccess(
            snapshot.UpdateNameAndColor("Second", null, committedAt.AddMinutes(2)));
        Assert.That(snapshot.Version, Is.EqualTo(7));

        await using var transaction = await scope.Context.Database.BeginTransactionAsync();
        FolderRepositoryAssertions.AssertSuccess(
            await scope.TagWriter.UpdateAsync(snapshot, expectedVersion: 5));
        var saved = await scope.UnitOfWork.SaveChangesAsync();

        FolderRepositoryAssertions.AssertErrorCode(saved, ErrorCodes.Common.PreconditionFailed);
        await transaction.RollbackAsync();

        await using var sql = await database.OpenConnectionAsync();
        var stored = await data.ReadTagAsync(sql, seeded.Id);
        Assert.Multiple(() =>
        {
            Assert.That(stored.Name, Is.EqualTo("Competing"));
            Assert.That(stored.NormalizedName, Is.EqualTo("COMPETING"));
            Assert.That(stored.Color, Is.EqualTo("#111111"));
            Assert.That(stored.Version, Is.EqualTo(6));
            Assert.That(stored.UpdatedAt, Is.EqualTo(committedAt));
            Assert.That(stored.DeletedAt, Is.Null);
        });
    }

    [TestCase(true, false)]
    [TestCase(false, false)]
    [TestCase(true, true)]
    [TestCase(false, true)]
    public async Task UpdateAsync_RP_53_DB_10_WithKeyOnlyAndUnchangedUpdates_ShouldCheckExpectedVersion(
        bool assignKey,
        bool concurrentColorChange)
    {
        var seeded = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Image",
            color: "#111111",
            version: 5,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        await using var scope = database!.CreateScope();
        var tracked = await data.LoadTrackedTagAsync(scope, seeded.Id);
        var snapshot = seeded.ToDomain();
        Assert.Multiple(() =>
        {
            Assert.That(tracked.Version, Is.EqualTo(5));
            Assert.That(snapshot.Version, Is.EqualTo(5));
            Assert.That(tracked.Name, Is.EqualTo(snapshot.Name));
        });

        var committedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        if (concurrentColorChange)
        {
            await using var competitor = await database.OpenConnectionAsync();
            await competitor.ExecuteAsync("""
                UPDATE tags
                SET color = '#999999', version = 6, updated_at = @CommittedAt
                WHERE id = @Id
                """, new { Id = seeded.Id, CommittedAt = committedAt });
        }

        if (assignKey)
        {
            FolderRepositoryAssertions.AssertSuccess(snapshot.AssignAutoTagKey(TagRepositoryTestData.ImageKey));
        }

        Assert.Multiple(() =>
        {
            Assert.That(snapshot.Version, Is.EqualTo(5));
            Assert.That(snapshot.UpdatedAt, Is.EqualTo(FolderRepositoryTestDatabase.CreatedAt));
        });

        await using var transaction = await scope.Context.Database.BeginTransactionAsync();
        FolderRepositoryAssertions.AssertSuccess(
            await scope.TagWriter.UpdateAsync(snapshot, expectedVersion: 5));
        Assert.That(scope.Context.Tags.Local.Single(), Is.SameAs(tracked));
        var saved = await scope.UnitOfWork.SaveChangesAsync();
        if (concurrentColorChange)
        {
            FolderRepositoryAssertions.AssertErrorCode(saved, ErrorCodes.Common.PreconditionFailed);
            await transaction.RollbackAsync();
        }
        else
        {
            FolderRepositoryAssertions.AssertSuccess(saved);
            await transaction.CommitAsync();
        }

        await using var sql = await database.OpenConnectionAsync();
        var stored = await data.ReadTagAsync(sql, seeded.Id);
        if (concurrentColorChange)
        {
            Assert.Multiple(() =>
            {
                Assert.That(stored.Color, Is.EqualTo("#999999"));
                Assert.That(stored.Version, Is.EqualTo(6));
                Assert.That(stored.UpdatedAt, Is.EqualTo(committedAt));
                Assert.That(stored.AutoTagKey, Is.Null);
                Assert.That(stored.Name, Is.EqualTo("Image"));
            });
        }
        else
        {
            Assert.Multiple(() =>
            {
                Assert.That(stored.AutoTagKey, Is.EqualTo(assignKey ? TagRepositoryTestData.ImageKey : null));
                Assert.That(stored.Version, Is.EqualTo(5));
                Assert.That(stored.UpdatedAt, Is.EqualTo(FolderRepositoryTestDatabase.CreatedAt));
                Assert.That(stored.Color, Is.EqualTo("#111111"));
            });
        }
    }

    [Test]
    public async Task UpdateAsync_RP_53_DB_11_WithConcurrentSameName_ShouldReturnTagNameConflictForLoser()
    {
        var seededAt = FolderRepositoryTestDatabase.CreatedAt;
        var first = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId, "Alpha", version: 5, id: 1, createdAt: seededAt, updatedAt: seededAt);
        var second = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId, "Beta", version: 5, id: 2, createdAt: seededAt, updatedAt: seededAt);
        var changedAt = seededAt.AddHours(1);
        await using var firstScope = database!.CreateScope();
        await using var secondScope = database.CreateScope();
        await using var firstTransaction = await firstScope.Context.Database.BeginTransactionAsync();
        await using var secondTransaction = await secondScope.Context.Database.BeginTransactionAsync();
        var firstLocked = FolderRepositoryAssertions.RequireSuccess(
            await firstScope.Tags.ReadForUpdateAsync(FolderRepositoryTestDatabase.SpaceId, [first.PublicId])).Single();
        var secondLocked = FolderRepositoryAssertions.RequireSuccess(
            await secondScope.Tags.ReadForUpdateAsync(FolderRepositoryTestDatabase.SpaceId, [second.PublicId])).Single();
        var firstFree = FolderRepositoryAssertions.RequireSuccess(
            await firstScope.TagNameConflicts.ExistsAsync(
                FolderRepositoryTestDatabase.SpaceId, "REPORT", firstLocked.Id));
        var secondFree = FolderRepositoryAssertions.RequireSuccess(
            await secondScope.TagNameConflicts.ExistsAsync(
                FolderRepositoryTestDatabase.SpaceId, "REPORT", secondLocked.Id));
        Assert.Multiple(() =>
        {
            Assert.That(firstFree, Is.False);
            Assert.That(secondFree, Is.False);
        });

        FolderRepositoryAssertions.AssertSuccess(firstLocked.Rename("Report", changedAt));
        FolderRepositoryAssertions.AssertSuccess(secondLocked.Rename("Report", changedAt));
        FolderRepositoryAssertions.AssertSuccess(
            await firstScope.TagWriter.UpdateAsync(firstLocked, expectedVersion: 5));
        FolderRepositoryAssertions.AssertSuccess(
            await secondScope.TagWriter.UpdateAsync(secondLocked, expectedVersion: 5));
        FolderRepositoryAssertions.AssertSuccess(await firstScope.UnitOfWork.SaveChangesAsync());
        await firstTransaction.CommitAsync();

        var failed = await secondScope.UnitOfWork.SaveChangesAsync();

        FolderRepositoryAssertions.AssertErrorCode(failed, ErrorCodes.Tag.NameConflict);
        await secondTransaction.RollbackAsync();

        await using var sql = await database.OpenConnectionAsync();
        var reportRows = await sql.QueryAsync<long>("""
            SELECT id FROM tags
            WHERE space_id = @SpaceId AND normalized_name = 'REPORT'
              AND status = 'ACTIVE'::tag_status_t
            """, new { SpaceId = FolderRepositoryTestDatabase.SpaceId });
        var firstRow = await data.ReadTagAsync(sql, first.Id);
        var secondRow = await data.ReadTagAsync(sql, second.Id);
        Assert.Multiple(() =>
        {
            Assert.That(reportRows, Is.EqualTo(new[] { first.Id }));
            Assert.That(firstRow.Name, Is.EqualTo("Report"));
            Assert.That(firstRow.NormalizedName, Is.EqualTo("REPORT"));
            Assert.That(firstRow.Version, Is.EqualTo(6));
            Assert.That(firstRow.UpdatedAt, Is.EqualTo(changedAt));
            Assert.That(secondRow.Name, Is.EqualTo("Beta"));
            Assert.That(secondRow.NormalizedName, Is.EqualTo("BETA"));
            Assert.That(secondRow.Version, Is.EqualTo(5));
            Assert.That(secondRow.UpdatedAt, Is.EqualTo(seededAt));
        });
    }

    [Test]
    public async Task UpdateAsync_RP_53_DB_12_WhenMergingKeyedSources_ShouldSaveSourceKeysBeforeTargetKey()
    {
        var seededAt = FolderRepositoryTestDatabase.CreatedAt;
        var sourceOne = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Image",
            createdByUserId: null,
            autoTagKey: TagRepositoryTestData.ImageKey,
            version: 5,
            id: 1,
            createdAt: seededAt,
            updatedAt: seededAt);
        var sourceTwo = await data.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Code",
            createdByUserId: null,
            autoTagKey: TagRepositoryTestData.CodeKey,
            version: 5,
            id: 2,
            createdAt: seededAt,
            updatedAt: seededAt);
        var targetUpdatedAt = seededAt.AddMinutes(5);
        var target = await data.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Target",
            color: "#abcdef",
            version: 8,
            id: 3,
            createdAt: seededAt,
            updatedAt: targetUpdatedAt);
        var mergedAt = seededAt.AddHours(1);
        await using var scope = database!.CreateScope();
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();
        var locked = FolderRepositoryAssertions.RequireSuccess(await scope.Tags.ReadForUpdateAsync(
            FolderRepositoryTestDatabase.SpaceId,
            [sourceOne.PublicId, sourceTwo.PublicId, target.PublicId]));
        var lockedOne = locked.Single(tag => tag.Id == sourceOne.Id);
        var lockedTwo = locked.Single(tag => tag.Id == sourceTwo.Id);
        var lockedTarget = locked.Single(tag => tag.Id == target.Id);
        var observedOne = lockedOne.Version;
        var observedTwo = lockedTwo.Version;

        FolderRepositoryAssertions.AssertSuccess(lockedOne.MergeInto(lockedTarget, mergedAt));
        FolderRepositoryAssertions.AssertSuccess(lockedTwo.MergeInto(lockedTarget, mergedAt));
        FolderRepositoryAssertions.AssertSuccess(
            await scope.TagWriter.UpdateAsync(lockedOne, expectedVersion: observedOne));
        FolderRepositoryAssertions.AssertSuccess(
            await scope.TagWriter.UpdateAsync(lockedTwo, expectedVersion: observedTwo));
        FolderRepositoryAssertions.AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());

        var firstSaveOne = await data.ReadTagInScopeAsync(scope, sourceOne.Id);
        var firstSaveTwo = await data.ReadTagInScopeAsync(scope, sourceTwo.Id);
        var firstSaveTarget = await data.ReadTagInScopeAsync(scope, target.Id);
        Assert.Multiple(() =>
        {
            Assert.That(firstSaveOne.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Deleted)));
            Assert.That(firstSaveOne.Version, Is.EqualTo(observedOne + 1));
            Assert.That(firstSaveOne.DeletedAt, Is.EqualTo(mergedAt));
            Assert.That(firstSaveOne.UpdatedAt, Is.EqualTo(mergedAt));
            Assert.That(firstSaveOne.AutoTagKey, Is.Null);
            Assert.That(firstSaveTwo.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Deleted)));
            Assert.That(firstSaveTwo.Version, Is.EqualTo(observedTwo + 1));
            Assert.That(firstSaveTwo.DeletedAt, Is.EqualTo(mergedAt));
            Assert.That(firstSaveTwo.UpdatedAt, Is.EqualTo(mergedAt));
            Assert.That(firstSaveTwo.AutoTagKey, Is.EqualTo(TagRepositoryTestData.CodeKey));
            Assert.That(firstSaveTarget.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Active)));
            Assert.That(firstSaveTarget.AutoTagKey, Is.Null);
            Assert.That(firstSaveTarget.Version, Is.EqualTo(8));
            Assert.That(firstSaveTarget.UpdatedAt, Is.EqualTo(targetUpdatedAt));
        });

        FolderRepositoryAssertions.AssertSuccess(
            await scope.TagWriter.UpdateAsync(lockedTarget, expectedVersion: 8));
        FolderRepositoryAssertions.AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());
        await transaction.CommitAsync();

        await using var sql = await database.OpenConnectionAsync();
        var storedOne = await data.ReadTagAsync(sql, sourceOne.Id);
        var storedTwo = await data.ReadTagAsync(sql, sourceTwo.Id);
        var storedTarget = await data.ReadTagAsync(sql, target.Id);
        var rows = await data.ReadTagsAsync(sql);
        Assert.Multiple(() =>
        {
            Assert.That(storedOne.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Deleted)));
            Assert.That(storedOne.Version, Is.EqualTo(6));
            Assert.That(storedOne.AutoTagKey, Is.Null);
            Assert.That(storedOne.DeletedAt, Is.EqualTo(mergedAt));
            Assert.That(storedTwo.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Deleted)));
            Assert.That(storedTwo.Version, Is.EqualTo(6));
            Assert.That(storedTwo.AutoTagKey, Is.EqualTo(TagRepositoryTestData.CodeKey));
            Assert.That(storedTwo.DeletedAt, Is.EqualTo(mergedAt));
            Assert.That(storedTarget.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Active)));
            Assert.That(storedTarget.AutoTagKey, Is.EqualTo(TagRepositoryTestData.ImageKey));
            Assert.That(storedTarget.Name, Is.EqualTo("Target"));
            Assert.That(storedTarget.Color, Is.EqualTo("#abcdef"));
            Assert.That(storedTarget.Version, Is.EqualTo(8));
            Assert.That(storedTarget.UpdatedAt, Is.EqualTo(targetUpdatedAt));
            Assert.That(
                rows.Where(row => row.AutoTagKey == TagRepositoryTestData.ImageKey).Select(row => row.Id),
                Is.EqualTo(new[] { target.Id }));
            Assert.That(
                rows.Where(row => row.AutoTagKey == TagRepositoryTestData.CodeKey).Select(row => row.Id),
                Is.EqualTo(new[] { sourceTwo.Id }));
        });
    }
}
