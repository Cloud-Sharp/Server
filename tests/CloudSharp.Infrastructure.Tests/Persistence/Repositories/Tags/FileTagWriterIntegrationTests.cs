using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Tags;
using Dapper;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Tags;

/// <summary>RP-55·56 IFileTagWriter의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Explicit]
[Category("Integration")]
[Category("TagRepositoryContract")]
[NonParallelizable]
public sealed class FileTagWriterIntegrationTests
{
    private FolderRepositoryTestDatabase? database;
    private TagRepositoryTestData? data;

    public enum FileTagForeignKeyCase
    {
        ForeignTag,
        ForeignMount,
        ForeignFile,
    }

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        TagRepositoryContractGate.EnsureEnabled();
        database = new FolderRepositoryTestDatabase("cloudsharp_file_tag_writer_tests");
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
    public async Task AddAsync_RP_55_DB_01_WithoutActiveTransaction_ShouldPropagateExceptionWithoutLink()
    {
        var tag = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "Tag");
        var file = await database!.InsertFileAsync(database.MountId, null, "File");
        var link = FileTag.Reconstitute(
            0,
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            file.Id,
            tag.Id,
            FolderRepositoryTestDatabase.UserId,
            FolderRepositoryTestDatabase.CreatedAt,
            deletedAt: null);
        await using var scope = database.CreateScope();
        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);

        Assert.ThrowsAsync<InvalidOperationException>(() => scope.FileTagWriter.AddAsync(link));

        await using var sql = await database.OpenConnectionAsync();
        var rows = await data!.ReadFileTagsAsync(sql, file.Id);
        Assert.Multiple(() =>
        {
            Assert.That(rows, Is.Empty);
            Assert.That(link.Id, Is.EqualTo(0));
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task AddAsync_RP_55_DB_02_WithHistoricalLink_ShouldStageThenAddDistinctLiveRow(bool userCreated)
    {
        var tag = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "Tag");
        var file = await database!.InsertFileAsync(database.MountId, null, "File");
        var historical = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            file.Id,
            tag.Id,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            deletedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(1));
        var createdAt = FolderRepositoryTestDatabase.CreatedAt.AddMinutes(5);
        long? createdBy = userCreated ? FolderRepositoryTestDatabase.UserId : null;
        var link = FileTag.Reconstitute(
            0,
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            file.Id,
            tag.Id,
            createdBy,
            createdAt,
            deletedAt: null);
        await using var sql = await database.OpenConnectionAsync();
        var historicalBefore = await data!.ReadFileTagAsync(sql, historical.Id);
        await using var scope = database.CreateScope();
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();
        await using var readerScope = database.CreateScope();

        var beforeSaveRows = await data!.ReadFileTagsInScopeAsync(scope, file.Id);
        var beforeSaveRead = FolderRepositoryAssertions.RequireSuccess(await scope.FileTags.ReadActiveAsync(file.Id));
        var beforeCommitReader = FolderRepositoryAssertions.RequireSuccess(await readerScope.FileTags.ReadActiveAsync(file.Id));
        Assert.Multiple(() =>
        {
            Assert.That(beforeSaveRows, Has.Count.EqualTo(1));
            Assert.That(beforeSaveRows[0].Id, Is.EqualTo(historical.Id));
            Assert.That(beforeSaveRead, Is.Empty);
            Assert.That(beforeCommitReader, Is.Empty);
        });

        FolderRepositoryAssertions.AssertSuccess(await scope.FileTagWriter.AddAsync(link));
        var stagedRows = await data!.ReadFileTagsInScopeAsync(scope, file.Id);
        var stagedRead = FolderRepositoryAssertions.RequireSuccess(await scope.FileTags.ReadActiveAsync(file.Id));
        Assert.Multiple(() =>
        {
            Assert.That(stagedRows, Has.Count.EqualTo(1));
            Assert.That(stagedRead, Is.Empty);
            Assert.That(link.Id, Is.EqualTo(0));
        });

        FolderRepositoryAssertions.AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());

        var afterSaveRows = await data!.ReadFileTagsInScopeAsync(scope, file.Id);
        var newRow = afterSaveRows.Single(row => row.Id != historical.Id);
        var afterSaveRead = FolderRepositoryAssertions.RequireSuccess(await scope.FileTags.ReadActiveAsync(file.Id));
        var beforeCommitReadAfterSave = FolderRepositoryAssertions.RequireSuccess(
            await readerScope.FileTags.ReadActiveAsync(file.Id));
        Assert.Multiple(() =>
        {
            Assert.That(afterSaveRows, Has.Count.EqualTo(2));
            Assert.That(newRow.Id, Is.Positive);
            Assert.That(newRow.SpaceId, Is.EqualTo(FolderRepositoryTestDatabase.SpaceId));
            Assert.That(newRow.MountId, Is.EqualTo(database.MountId));
            Assert.That(newRow.FileId, Is.EqualTo(file.Id));
            Assert.That(newRow.TagId, Is.EqualTo(tag.Id));
            Assert.That(newRow.CreatedByUserId, Is.EqualTo(createdBy));
            Assert.That(newRow.CreatedAt, Is.EqualTo(createdAt));
            Assert.That(newRow.DeletedAt, Is.Null);
            Assert.That(link.Id, Is.EqualTo(0));
            Assert.That(afterSaveRead, Has.Count.EqualTo(1));
            Assert.That(afterSaveRead[0].Id, Is.EqualTo(newRow.Id));
            Assert.That(afterSaveRead[0].CreatedByUserId, Is.EqualTo(createdBy));
            Assert.That(beforeCommitReadAfterSave, Is.Empty);
        });

        await transaction.CommitAsync();

        var storedRows = await data!.ReadFileTagsAsync(sql, file.Id);
        var storedHistorical = await data!.ReadFileTagAsync(sql, historical.Id);
        var readerAfterCommit = FolderRepositoryAssertions.RequireSuccess(
            await readerScope.FileTags.ReadActiveAsync(file.Id));
        Assert.Multiple(() =>
        {
            Assert.That(storedRows, Has.Count.EqualTo(2));
            Assert.That(storedHistorical, Is.EqualTo(historicalBefore));
            Assert.That(storedRows.Single(row => row.Id == newRow.Id), Is.EqualTo(newRow));
            Assert.That(readerAfterCommit, Has.Count.EqualTo(1));
            Assert.That(readerAfterCommit[0].Id, Is.EqualTo(newRow.Id));
        });
    }

    [Test]
    public async Task AddAsync_RP_55_DB_03_WithConcurrentSameLiveLink_ShouldReturnFileTagConflictForLoser()
    {
        var tag = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "Tag");
        var file = await database!.InsertFileAsync(database.MountId, null, "File");
        var firstCreatedAt = FolderRepositoryTestDatabase.CreatedAt.AddMinutes(1);
        var secondCreatedAt = FolderRepositoryTestDatabase.CreatedAt.AddMinutes(2);
        var firstLink = FileTag.Reconstitute(
            0,
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            file.Id,
            tag.Id,
            FolderRepositoryTestDatabase.UserId,
            firstCreatedAt,
            deletedAt: null);
        var secondLink = FileTag.Reconstitute(
            0,
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            file.Id,
            tag.Id,
            createdByUserId: null,
            createdAt: secondCreatedAt,
            deletedAt: null);
        await using var firstScope = database.CreateScope();
        await using var secondScope = database.CreateScope();
        await using var firstTransaction = await firstScope.Context.Database.BeginTransactionAsync();
        await using var secondTransaction = await secondScope.Context.Database.BeginTransactionAsync();

        var firstLocked = FolderRepositoryAssertions.RequireSuccess(
            await firstScope.Tags.ReadActiveForShareAsync(
                FolderRepositoryTestDatabase.SpaceId, [tag.PublicId]));
        var secondLocked = FolderRepositoryAssertions.RequireSuccess(
            await secondScope.Tags.ReadActiveForShareAsync(
                FolderRepositoryTestDatabase.SpaceId, [tag.PublicId]));
        var firstLinks = FolderRepositoryAssertions.RequireSuccess(
            await firstScope.FileTags.ReadActiveAsync(file.Id));
        var secondLinks = FolderRepositoryAssertions.RequireSuccess(
            await secondScope.FileTags.ReadActiveAsync(file.Id));
        Assert.Multiple(() =>
        {
            Assert.That(firstLocked, Has.Count.EqualTo(1));
            Assert.That(secondLocked, Has.Count.EqualTo(1));
            Assert.That(firstLinks, Is.Empty);
            Assert.That(secondLinks, Is.Empty);
        });

        FolderRepositoryAssertions.AssertSuccess(await firstScope.FileTagWriter.AddAsync(firstLink));
        FolderRepositoryAssertions.AssertSuccess(await secondScope.FileTagWriter.AddAsync(secondLink));
        FolderRepositoryAssertions.AssertSuccess(await firstScope.UnitOfWork.SaveChangesAsync());
        await firstTransaction.CommitAsync();

        var failed = await secondScope.UnitOfWork.SaveChangesAsync();

        FolderRepositoryAssertions.AssertErrorCode(failed, ErrorCodes.Tag.FileTagConflict);
        await secondTransaction.RollbackAsync();

        await using var sql = await database.OpenConnectionAsync();
        var rows = await data!.ReadFileTagsAsync(sql, file.Id);
        Assert.Multiple(() =>
        {
            Assert.That(rows, Has.Count.EqualTo(1));
            Assert.That(rows[0].DeletedAt, Is.Null);
            Assert.That(rows[0].CreatedByUserId, Is.EqualTo(FolderRepositoryTestDatabase.UserId));
            Assert.That(rows[0].CreatedAt, Is.EqualTo(firstCreatedAt));
        });
    }

    [TestCase(FileTagForeignKeyCase.ForeignTag, "fk_file_tags_tag")]
    [TestCase(FileTagForeignKeyCase.ForeignMount, "fk_file_tags_mount")]
    [TestCase(FileTagForeignKeyCase.ForeignFile, "fk_file_tags_file")]
    public async Task AddAsync_RP_55_DB_04_WithCompositeForeignKeyMismatch_ShouldReturnDbConstraintViolation(
        FileTagForeignKeyCase mismatch,
        string expectedConstraint)
    {
        var localTag = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "Local tag");
        var foreignTag = await data!.InsertTagAsync(FolderRepositoryTestDatabase.OtherSpaceId, "Foreign tag");
        var file = await database!.InsertFileAsync(database.MountId, null, "File");
        var sameSpaceOtherMountFile = await database.InsertFileAsync(database.OtherMountId, null, "Other mount file");
        var foreignFile = await database.InsertFileAsync(database.ForeignMountId, null, "Foreign file");
        var (spaceId, mountId, fileId, tagId) = mismatch switch
        {
            FileTagForeignKeyCase.ForeignTag => (
                FolderRepositoryTestDatabase.SpaceId, database.MountId, file.Id, foreignTag.Id),
            FileTagForeignKeyCase.ForeignMount => (
                FolderRepositoryTestDatabase.SpaceId, database.ForeignMountId, foreignFile.Id, localTag.Id),
            _ => (
                FolderRepositoryTestDatabase.SpaceId, database.MountId, sameSpaceOtherMountFile.Id, localTag.Id),
        };
        var link = FileTag.Reconstitute(
            0,
            spaceId,
            mountId,
            fileId,
            tagId,
            FolderRepositoryTestDatabase.UserId,
            FolderRepositoryTestDatabase.CreatedAt,
            deletedAt: null);
        await using var scope = database.CreateScope();
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();

        FolderRepositoryAssertions.AssertSuccess(await scope.FileTagWriter.AddAsync(link));
        var saved = await scope.UnitOfWork.SaveChangesAsync();

        var error = saved.Errors.OfType<DbConstraintViolationError>().SingleOrDefault();
        Assert.That(error, Is.Not.Null, saved.ToString());
        Assert.Multiple(() =>
        {
            Assert.That(error!.Kind, Is.EqualTo(DbConstraintKind.ForeignKey));
            Assert.That(error.SqlState, Is.EqualTo("23503"));
            Assert.That(error.ConstraintName, Is.EqualTo(expectedConstraint));
        });
        await transaction.RollbackAsync();

        await using var sql = await database.OpenConnectionAsync();
        Assert.That(await sql.QuerySingleAsync<long>("SELECT COUNT(*) FROM file_tags"), Is.Zero);
    }

    [Test]
    public async Task UpdateAsync_RP_55_DB_05_WithoutActiveTransaction_ShouldPropagateExceptionWithoutChange()
    {
        var tag = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "Tag");
        var file = await database!.InsertFileAsync(database.MountId, null, "File");
        var seeded = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId, database.MountId, file.Id, tag.Id);
        var snapshot = seeded.ToDomain();
        FolderRepositoryAssertions.AssertSuccess(
            snapshot.Remove(FolderRepositoryTestDatabase.CreatedAt.AddHours(1)));
        await using var scope = database.CreateScope();
        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);

        Assert.ThrowsAsync<InvalidOperationException>(() => scope.FileTagWriter.UpdateAsync(snapshot));

        await using var sql = await database.OpenConnectionAsync();
        Assert.That((await data!.ReadFileTagAsync(sql, seeded.Id)).DeletedAt, Is.Null);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task UpdateAsync_RP_55_DB_06_WithRemovedLink_ShouldStageDeleteAtAndReuseTrackedEntity(bool trackExisting)
    {
        var firstTag = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "T1");
        var secondTag = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "T2");
        var file = await database!.InsertFileAsync(database.MountId, null, "File");
        var firstLink = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            file.Id,
            firstTag.Id,
            createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(1));
        var secondLink = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            file.Id,
            secondTag.Id,
            createdByUserId: null,
            createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(2));
        var removeAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        await using var sql = await database.OpenConnectionAsync();
        var firstLinkBefore = await data!.ReadFileTagAsync(sql, firstLink.Id);
        var secondLinkBefore = await data!.ReadFileTagAsync(sql, secondLink.Id);
        await using var scope = database.CreateScope();
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();
        FileTagEntity? tracked = null;
        if (trackExisting)
        {
            tracked = await data!.LoadTrackedFileTagAsync(scope, firstLink.Id);
        }

        await using var readerScope = database.CreateScope();
        var beforeLinks = FolderRepositoryAssertions.RequireSuccess(await scope.FileTags.ReadActiveAsync(file.Id));
        Assert.That(beforeLinks, Has.Count.EqualTo(2));
        var snapshot = beforeLinks.Single(link => link.Id == firstLink.Id);
        FolderRepositoryAssertions.AssertSuccess(snapshot.Remove(removeAt));
        FolderRepositoryAssertions.AssertSuccess(await scope.FileTagWriter.UpdateAsync(snapshot));
        if (tracked is not null)
        {
            Assert.That(scope.Context.FileTags.Local.Single(), Is.SameAs(tracked));
        }

        var beforeSaveRows = await data!.ReadFileTagsInScopeAsync(scope, file.Id);
        var beforeSaveFirst = beforeSaveRows.Single(row => row.Id == firstLink.Id);
        var beforeSaveRead = FolderRepositoryAssertions.RequireSuccess(await scope.FileTags.ReadActiveAsync(file.Id));
        var beforeCommitRead = FolderRepositoryAssertions.RequireSuccess(await readerScope.FileTags.ReadActiveAsync(file.Id));
        Assert.Multiple(() =>
        {
            Assert.That(beforeSaveFirst.DeletedAt, Is.Null);
            Assert.That(beforeSaveRead, Has.Count.EqualTo(2));
            Assert.That(beforeCommitRead, Has.Count.EqualTo(2));
        });

        FolderRepositoryAssertions.AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());

        var afterSaveRows = await data!.ReadFileTagsInScopeAsync(scope, file.Id);
        var afterSaveRead = FolderRepositoryAssertions.RequireSuccess(await scope.FileTags.ReadActiveAsync(file.Id));
        var beforeCommitReadAfterSave = FolderRepositoryAssertions.RequireSuccess(
            await readerScope.FileTags.ReadActiveAsync(file.Id));
        Assert.Multiple(() =>
        {
            Assert.That(afterSaveRows.Single(row => row.Id == firstLink.Id).DeletedAt, Is.EqualTo(removeAt));
            Assert.That(afterSaveRows.Single(row => row.Id == secondLink.Id).DeletedAt, Is.Null);
            Assert.That(afterSaveRead, Has.Count.EqualTo(1));
            Assert.That(afterSaveRead[0].Id, Is.EqualTo(secondLink.Id));
            Assert.That(beforeCommitReadAfterSave, Has.Count.EqualTo(2));
        });

        await transaction.CommitAsync();

        var storedFirst = await data!.ReadFileTagAsync(sql, firstLink.Id);
        var storedSecond = await data!.ReadFileTagAsync(sql, secondLink.Id);
        var readerAfterCommit = FolderRepositoryAssertions.RequireSuccess(
            await readerScope.FileTags.ReadActiveAsync(file.Id));
        Assert.Multiple(() =>
        {
            Assert.That(storedFirst, Is.EqualTo(firstLinkBefore with { DeletedAt = removeAt }));
            Assert.That(storedSecond, Is.EqualTo(secondLinkBefore));
            Assert.That(readerAfterCommit, Has.Count.EqualTo(1));
            Assert.That(readerAfterCommit[0].Id, Is.EqualTo(secondLink.Id));
        });
    }

    [Test]
    public async Task UpdateAsync_RP_55_DB_07_WithLinkSetReplacement_ShouldSaveLinksAndFileVersionAtomically()
    {
        var firstTag = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "T1");
        var secondTag = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "T2");
        var thirdTag = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "T3");
        var file = await database!.InsertFileAsync(database.MountId, null, "File", version: 5);
        var firstLink = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            file.Id,
            firstTag.Id,
            createdByUserId: FolderRepositoryTestDatabase.UserId,
            createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(1));
        var secondLink = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            file.Id,
            secondTag.Id,
            createdByUserId: null,
            createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(2));
        var changedAt = FolderRepositoryTestDatabase.UpdatedAt.AddMinutes(30);
        await using var sql = await database.OpenConnectionAsync();
        var firstLinkBefore = await data!.ReadFileTagAsync(sql, firstLink.Id);
        var secondLinkBefore = await data!.ReadFileTagAsync(sql, secondLink.Id);
        var fileBefore = await data!.ReadFileVersionAsync(sql, file.Id);
        await using var scope = database.CreateScope();
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();

        var lockedTags = FolderRepositoryAssertions.RequireSuccess(
            await scope.Tags.ReadActiveForShareAsync(
                FolderRepositoryTestDatabase.SpaceId, [firstTag.PublicId, thirdTag.PublicId]));
        Assert.That(lockedTags, Has.Count.EqualTo(2));
        var links = FolderRepositoryAssertions.RequireSuccess(await scope.FileTags.ReadActiveAsync(file.Id));
        Assert.That(links, Has.Count.EqualTo(2));
        var linkToRemove = links.Single(link => link.TagId == secondTag.Id);
        var fileSnapshot = FolderRepositoryAssertions.RequireSuccess(
            await scope.FileReader.ReadAsync(database.MountId, file.PublicId!.Value));
        Assert.That(fileSnapshot, Is.Not.Null);
        Assert.That(fileSnapshot!.File.Version, Is.EqualTo(5));

        FolderRepositoryAssertions.AssertSuccess(linkToRemove.Remove(changedAt));
        FolderRepositoryAssertions.AssertSuccess(await scope.FileTagWriter.UpdateAsync(linkToRemove));
        var newLink = FileTag.Reconstitute(
            0,
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            file.Id,
            thirdTag.Id,
            FolderRepositoryTestDatabase.UserId,
            changedAt,
            deletedAt: null);
        FolderRepositoryAssertions.AssertSuccess(await scope.FileTagWriter.AddAsync(newLink));
        FolderRepositoryAssertions.AssertSuccess(fileSnapshot.File.MarkTagsChanged(changedAt));
        FolderRepositoryAssertions.AssertSuccess(
            await scope.FileWriter.UpdateAsync(fileSnapshot.File, expectedVersion: 5));
        FolderRepositoryAssertions.AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());
        await transaction.CommitAsync();

        var storedLinks = await data!.ReadFileTagsAsync(sql, file.Id);
        var storedFirst = storedLinks.Single(row => row.Id == firstLink.Id);
        var storedSecond = storedLinks.Single(row => row.Id == secondLink.Id);
        var storedThird = storedLinks.Single(row => row.TagId == thirdTag.Id);
        var storedFile = await data!.ReadFileVersionAsync(sql, file.Id);
        Assert.Multiple(() =>
        {
            Assert.That(storedLinks, Has.Count.EqualTo(3));
            Assert.That(storedFirst, Is.EqualTo(firstLinkBefore));
            Assert.That(storedSecond, Is.EqualTo(secondLinkBefore with { DeletedAt = changedAt }));
            Assert.That(storedSecond.CreatedByUserId, Is.Null);
            Assert.That(storedThird.Id, Is.Positive);
            Assert.That(storedThird.FileId, Is.EqualTo(file.Id));
            Assert.That(storedThird.TagId, Is.EqualTo(thirdTag.Id));
            Assert.That(storedThird.CreatedByUserId, Is.EqualTo(FolderRepositoryTestDatabase.UserId));
            Assert.That(storedThird.CreatedAt, Is.EqualTo(changedAt));
            Assert.That(storedThird.DeletedAt, Is.Null);
            Assert.That(newLink.Id, Is.EqualTo(0));
            Assert.That(storedFile.Version, Is.EqualTo(6));
            Assert.That(storedFile.UpdatedAt, Is.EqualTo(changedAt));
            Assert.That(fileBefore.Version, Is.EqualTo(5));
        });
    }

    [Test]
    public async Task UpdateAsync_RP_55_DB_08_WhenCompetingFileRenameWins_ShouldReturnPreconditionFailed()
    {
        var firstTag = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "T1");
        var secondTag = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "T2");
        var file = await database!.InsertFileAsync(database.MountId, null, "Original", version: 5);
        var firstLink = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            file.Id,
            firstTag.Id,
            createdAt: FolderRepositoryTestDatabase.CreatedAt);
        var committedAt = FolderRepositoryTestDatabase.UpdatedAt.AddMinutes(10);
        var changedAt = committedAt.AddMinutes(10);
        await using var scope = database.CreateScope();
        var fileSnapshot = FolderRepositoryAssertions.RequireSuccess(
            await scope.FileReader.ReadAsync(database.MountId, file.PublicId!.Value));
        Assert.That(fileSnapshot, Is.Not.Null);
        var links = FolderRepositoryAssertions.RequireSuccess(await scope.FileTags.ReadActiveAsync(file.Id));
        Assert.Multiple(() =>
        {
            Assert.That(fileSnapshot!.File.Version, Is.EqualTo(5));
            Assert.That(links, Has.Count.EqualTo(1));
            Assert.That(links[0].Id, Is.EqualTo(firstLink.Id));
        });

        await using (var competitorScope = database.CreateScope())
        await using (var competitorTransaction = await competitorScope.Context.Database.BeginTransactionAsync())
        {
            var competingSnapshot = FolderRepositoryAssertions.RequireSuccess(
                await competitorScope.FileReader.ReadAsync(database.MountId, file.PublicId!.Value));
            Assert.That(competingSnapshot, Is.Not.Null);
            FolderRepositoryAssertions.AssertSuccess(
                competingSnapshot!.File.Rename("Competing", committedAt));
            FolderRepositoryAssertions.AssertSuccess(
                await competitorScope.FileWriter.UpdateAsync(competingSnapshot.File, expectedVersion: 5));
            FolderRepositoryAssertions.AssertSuccess(await competitorScope.UnitOfWork.SaveChangesAsync());
            await competitorTransaction.CommitAsync();
        }

        await using var transaction = await scope.Context.Database.BeginTransactionAsync();
        var linkToRemove = links[0];
        FolderRepositoryAssertions.AssertSuccess(linkToRemove.Remove(changedAt));
        FolderRepositoryAssertions.AssertSuccess(await scope.FileTagWriter.UpdateAsync(linkToRemove));
        var newLink = FileTag.Reconstitute(
            0,
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            file.Id,
            secondTag.Id,
            FolderRepositoryTestDatabase.UserId,
            changedAt,
            deletedAt: null);
        FolderRepositoryAssertions.AssertSuccess(await scope.FileTagWriter.AddAsync(newLink));
        FolderRepositoryAssertions.AssertSuccess(fileSnapshot!.File.MarkTagsChanged(changedAt));
        FolderRepositoryAssertions.AssertSuccess(
            await scope.FileWriter.UpdateAsync(fileSnapshot.File, expectedVersion: 5));
        var saved = await scope.UnitOfWork.SaveChangesAsync();

        FolderRepositoryAssertions.AssertErrorCode(saved, ErrorCodes.Common.PreconditionFailed);
        await transaction.RollbackAsync();

        await using var sql = await database.OpenConnectionAsync();
        var storedFile = await data!.ReadFileVersionAsync(sql, file.Id);
        var storedLinks = await data!.ReadFileTagsAsync(sql, file.Id);
        Assert.Multiple(() =>
        {
            Assert.That(storedFile.Name, Is.EqualTo("Competing"));
            Assert.That(storedFile.Version, Is.EqualTo(6));
            Assert.That(storedFile.UpdatedAt, Is.EqualTo(committedAt));
            Assert.That(storedLinks, Has.Count.EqualTo(1));
            Assert.That(storedLinks[0].Id, Is.EqualTo(firstLink.Id));
            Assert.That(storedLinks[0].DeletedAt, Is.Null);
            Assert.That(storedLinks.Any(link => link.TagId == secondTag.Id), Is.False);
        });
    }

    [Test]
    public async Task RemoveByTagAsync_RP_56_DB_01_WithoutActiveTransaction_ShouldPropagateExceptionWithoutChange()
    {
        var tag = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "Tag");
        var file = await database!.InsertFileAsync(database.MountId, null, "File");
        var link = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId, database.MountId, file.Id, tag.Id);
        await using var scope = database.CreateScope();
        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);

        Assert.ThrowsAsync<InvalidOperationException>(
            () => scope.FileTagWriter.RemoveByTagAsync(
                tag.Id, FolderRepositoryTestDatabase.CreatedAt.AddHours(1)));

        await using var sql = await database.OpenConnectionAsync();
        Assert.That((await data!.ReadFileTagAsync(sql, link.Id)).DeletedAt, Is.Null);
    }

    [Test]
    public async Task RemoveByTagAsync_RP_56_DB_02_WithLinkedTag_ShouldBulkRemoveLiveLinksBeforeTagSave()
    {
        var tag = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Image",
            createdByUserId: null,
            autoTagKey: TagRepositoryTestData.ImageKey,
            version: 5,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        var otherTag = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "Other");
        var firstFile = await database!.InsertFileAsync(database.MountId, null, "F1", version: 3);
        var secondFile = await database!.InsertFileAsync(database.OtherMountId, null, "F2", version: 5);
        var firstLink = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            firstFile.Id,
            tag.Id,
            createdAt: FolderRepositoryTestDatabase.CreatedAt);
        var secondLink = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.OtherMountId,
            secondFile.Id,
            tag.Id,
            createdByUserId: null,
            createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(1));
        var historicalLink = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            firstFile.Id,
            tag.Id,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            deletedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(5));
        var otherLink = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            firstFile.Id,
            otherTag.Id,
            createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(2));
        var deletedAt = FolderRepositoryTestDatabase.UpdatedAt.AddHours(1);
        await using var sql = await database.OpenConnectionAsync();
        var rowsBefore = await data!.ReadFileTagsAsync(sql);
        var firstFileBefore = await data!.ReadFileVersionAsync(sql, firstFile.Id);
        var secondFileBefore = await data!.ReadFileVersionAsync(sql, secondFile.Id);
        await using var scope = database.CreateScope();
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();

        var locked = FolderRepositoryAssertions.RequireSuccess(
            await scope.Tags.ReadForUpdateAsync(
                FolderRepositoryTestDatabase.SpaceId, [tag.PublicId])).Single();
        var observedVersion = locked.Version;
        FolderRepositoryAssertions.AssertSuccess(locked.Delete(deletedAt));
        FolderRepositoryAssertions.AssertSuccess(
            await scope.TagWriter.UpdateAsync(locked, expectedVersion: observedVersion));
        Result removed;
        using (var recorder = new NpgsqlCommandRecorder())
        {
            recorder.Clear();
            removed = await scope.FileTagWriter.RemoveByTagAsync(tag.Id, deletedAt);
            Assert.Multiple(() =>
            {
                Assert.That(recorder.Statements, Has.Count.EqualTo(1), removed.ToString());
                Assert.That(recorder.UpdateTargets, Is.EqualTo(new[] { "FILE_TAGS" }));
                Assert.That(recorder.Queries, Is.Empty);
            });
        }

        FolderRepositoryAssertions.AssertSuccess(removed);
        var inScopeLinks = (await data!.ReadFileTagsInScopeAsync(scope, firstFile.Id))
            .Concat(await data!.ReadFileTagsInScopeAsync(scope, secondFile.Id))
            .ToArray();
        var inScopeTag = await data!.ReadTagInScopeAsync(scope, tag.Id);
        await using var readerSql = await database.OpenConnectionAsync();
        var readerLinks = await data!.ReadFileTagsAsync(readerSql);
        var readerTag = await data!.ReadTagAsync(readerSql, tag.Id);
        Assert.Multiple(() =>
        {
            Assert.That(
                scope.Context.ChangeTracker.Entries().Any(entry => entry.Entity is FileTagEntity), Is.False);
            Assert.That(inScopeLinks.Single(row => row.Id == firstLink.Id).DeletedAt, Is.EqualTo(deletedAt));
            Assert.That(inScopeLinks.Single(row => row.Id == secondLink.Id).DeletedAt, Is.EqualTo(deletedAt));
            Assert.That(inScopeLinks.Single(row => row.Id == historicalLink.Id).DeletedAt,
                Is.EqualTo(FolderRepositoryTestDatabase.CreatedAt.AddMinutes(5)));
            Assert.That(inScopeLinks.Single(row => row.Id == otherLink.Id).DeletedAt, Is.Null);
            Assert.That(inScopeTag.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Active)));
            Assert.That(inScopeTag.Version, Is.EqualTo(observedVersion));
            Assert.That(readerLinks, Is.EqualTo(rowsBefore));
            Assert.That(readerTag.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Active)));
        });

        FolderRepositoryAssertions.AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());
        await transaction.CommitAsync();

        var tagsAfter = await data!.ReadTagAsync(sql, tag.Id);
        var linksAfter = await data!.ReadFileTagsAsync(sql);
        var firstFileAfter = await data!.ReadFileVersionAsync(sql, firstFile.Id);
        var secondFileAfter = await data!.ReadFileVersionAsync(sql, secondFile.Id);
        Assert.Multiple(() =>
        {
            Assert.That(tagsAfter.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Deleted)));
            Assert.That(tagsAfter.Version, Is.EqualTo(observedVersion + 1));
            Assert.That(tagsAfter.DeletedAt, Is.EqualTo(deletedAt));
            Assert.That(tagsAfter.UpdatedAt, Is.EqualTo(deletedAt));
            Assert.That(tagsAfter.AutoTagKey, Is.EqualTo(TagRepositoryTestData.ImageKey));
            Assert.That(linksAfter, Has.Count.EqualTo(rowsBefore.Count));
            foreach (var row in linksAfter)
            {
                var before = rowsBefore.Single(candidate => candidate.Id == row.Id);
                if (row.Id == firstLink.Id || row.Id == secondLink.Id)
                {
                    Assert.That(row, Is.EqualTo(before with { DeletedAt = deletedAt }));
                }
                else
                {
                    Assert.That(row, Is.EqualTo(before));
                }
            }

            Assert.That(firstFileAfter, Is.EqualTo(firstFileBefore));
            Assert.That(secondFileAfter, Is.EqualTo(secondFileBefore));
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task RemoveByTagAsync_RP_56_DB_03_WithoutLiveLinks_ShouldLeaveHistoricalRowsUnchanged(
        bool hasHistoricalLink)
    {
        var tag = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "Tag");
        var file = await database!.InsertFileAsync(database.MountId, null, "File");
        if (hasHistoricalLink)
        {
            await data!.InsertFileTagAsync(
                FolderRepositoryTestDatabase.SpaceId,
                database.MountId,
                file.Id,
                tag.Id,
                createdAt: FolderRepositoryTestDatabase.CreatedAt,
                deletedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(10));
        }

        var deletedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        await using var sql = await database.OpenConnectionAsync();
        var rowsBefore = await data!.ReadFileTagsAsync(sql);
        await using var scope = database.CreateScope();
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();
        FolderRepositoryAssertions.AssertSuccess(
            await scope.Tags.ReadForUpdateAsync(FolderRepositoryTestDatabase.SpaceId, [tag.PublicId]));

        FolderRepositoryAssertions.AssertSuccess(
            await scope.FileTagWriter.RemoveByTagAsync(tag.Id, deletedAt));
        await transaction.CommitAsync();

        var rowsAfter = await data!.ReadFileTagsAsync(sql);
        Assert.Multiple(() =>
        {
            Assert.That(rowsAfter, Has.Count.EqualTo(rowsBefore.Count));
            Assert.That(rowsAfter, Is.EqualTo(rowsBefore));
        });
    }

    [Test]
    public async Task RemoveByTagAsync_RP_56_DB_04_WhenExecutorFails_ShouldRollbackTagAndLinkRemovals()
    {
        var tag = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Tag",
            version: 5,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        var firstFile = await database!.InsertFileAsync(database.MountId, null, "F1");
        var secondFile = await database!.InsertFileAsync(database.OtherMountId, null, "F2");
        var firstLink = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId, database.MountId, firstFile.Id, tag.Id);
        var secondLink = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId, database.OtherMountId, secondFile.Id, tag.Id);
        var deletedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        await using var sql = await database.OpenConnectionAsync();
        var tagBefore = await data!.ReadTagAsync(sql, tag.Id);
        var linksBefore = await data!.ReadFileTagsAsync(sql);
        await using var scope = database.CreateScope();

        var executed = await scope.Executor.ExecuteAsync(async cancellationToken =>
        {
            var locked = FolderRepositoryAssertions.RequireSuccess(
                await scope.Tags.ReadForUpdateAsync(
                    FolderRepositoryTestDatabase.SpaceId, [tag.PublicId], cancellationToken)).Single();
            FolderRepositoryAssertions.AssertSuccess(locked.Delete(deletedAt));
            FolderRepositoryAssertions.AssertSuccess(
                await scope.TagWriter.UpdateAsync(locked, expectedVersion: 5, cancellationToken));
            FolderRepositoryAssertions.AssertSuccess(
                await scope.FileTagWriter.RemoveByTagAsync(tag.Id, deletedAt, cancellationToken));
            FolderRepositoryAssertions.AssertSuccess(
                await scope.UnitOfWork.SaveChangesAsync(cancellationToken));

            var tagRow = await data!.ReadTagInScopeAsync(scope, tag.Id, cancellationToken);
            var firstRows = await data!.ReadFileTagsInScopeAsync(scope, firstFile.Id, cancellationToken);
            var secondRows = await data!.ReadFileTagsInScopeAsync(scope, secondFile.Id, cancellationToken);
            Assert.Multiple(() =>
            {
                Assert.That(tagRow.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Deleted)));
                Assert.That(tagRow.DeletedAt, Is.EqualTo(deletedAt));
                Assert.That(firstRows.Single(row => row.Id == firstLink.Id).DeletedAt, Is.EqualTo(deletedAt));
                Assert.That(secondRows.Single(row => row.Id == secondLink.Id).DeletedAt, Is.EqualTo(deletedAt));
            });
            return Result.Fail("Intentional rollback");
        });

        Assert.That(executed.IsFailed, Is.True);
        var tagAfter = await data!.ReadTagAsync(sql, tag.Id);
        var linksAfter = await data!.ReadFileTagsAsync(sql);
        Assert.Multiple(() =>
        {
            Assert.That(tagAfter, Is.EqualTo(tagBefore));
            Assert.That(linksAfter, Is.EqualTo(linksBefore));
        });
    }

    [Test]
    public async Task MergeByTagAsync_RP_56_DB_05_WithoutActiveTransaction_ShouldPropagateExceptionWithoutChange()
    {
        var source = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "Source");
        var target = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "Target");
        var file = await database!.InsertFileAsync(database.MountId, null, "File");
        var link = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId, database.MountId, file.Id, source.Id);
        await using var scope = database.CreateScope();
        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);

        Assert.ThrowsAsync<InvalidOperationException>(
            () => scope.FileTagWriter.MergeByTagAsync(
                source.Id, target.Id, FolderRepositoryTestDatabase.CreatedAt.AddHours(1)));

        await using var sql = await database.OpenConnectionAsync();
        var stored = await data!.ReadFileTagAsync(sql, link.Id);
        Assert.Multiple(() =>
        {
            Assert.That(stored.TagId, Is.EqualTo(source.Id));
            Assert.That(stored.DeletedAt, Is.Null);
        });
    }

    [Test]
    public async Task MergeByTagAsync_RP_56_DB_06_WithOverlappingLinks_ShouldMoveAndRemoveInOneStatement()
    {
        var source = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Source",
            createdByUserId: null,
            autoTagKey: TagRepositoryTestData.ImageKey,
            version: 5,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        var target = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Target",
            createdByUserId: null,
            autoTagKey: TagRepositoryTestData.CodeKey,
            version: 7,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        var otherTag = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "Other");
        var firstFile = await database!.InsertFileAsync(database.MountId, null, "F1", version: 2);
        var secondFile = await database!.InsertFileAsync(database.OtherMountId, null, "F2", version: 3);
        var thirdFile = await database!.InsertFileAsync(database.MountId, null, "F3", version: 4);
        var fourthFile = await database!.InsertFileAsync(database.OtherMountId, null, "F4", version: 5);
        var firstSourceLink = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            firstFile.Id,
            source.Id,
            createdByUserId: FolderRepositoryTestDatabase.UserId,
            createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(1));
        var secondSourceLink = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.OtherMountId,
            secondFile.Id,
            source.Id,
            createdByUserId: null,
            createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(2));
        var thirdSourceLink = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            thirdFile.Id,
            source.Id,
            createdByUserId: FolderRepositoryTestDatabase.UserId,
            createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(3));
        var thirdTargetLink = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            thirdFile.Id,
            target.Id,
            createdByUserId: FolderRepositoryTestDatabase.UserId,
            createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(4));
        var fourthTargetLink = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.OtherMountId,
            fourthFile.Id,
            target.Id,
            createdByUserId: null,
            createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(5));
        var firstHistoricalTarget = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            firstFile.Id,
            target.Id,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            deletedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(10));
        var thirdHistoricalSource = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            thirdFile.Id,
            source.Id,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            deletedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(11));
        var thirdOtherLink = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            thirdFile.Id,
            otherTag.Id,
            createdByUserId: FolderRepositoryTestDatabase.UserId,
            createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(6));
        var mergedAt = FolderRepositoryTestDatabase.UpdatedAt.AddHours(1);
        await using var sql = await database.OpenConnectionAsync();
        var rowsBefore = await data!.ReadFileTagsAsync(sql);
        var sourceBefore = await data!.ReadTagAsync(sql, source.Id);
        var targetBefore = await data!.ReadTagAsync(sql, target.Id);
        var filesBefore = new[]
        {
            await data!.ReadFileVersionAsync(sql, firstFile.Id),
            await data!.ReadFileVersionAsync(sql, secondFile.Id),
            await data!.ReadFileVersionAsync(sql, thirdFile.Id),
            await data!.ReadFileVersionAsync(sql, fourthFile.Id),
        };
        await using var scope = database.CreateScope();
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();

        var locked = FolderRepositoryAssertions.RequireSuccess(
            await scope.Tags.ReadForUpdateAsync(
                FolderRepositoryTestDatabase.SpaceId, [source.PublicId, target.PublicId]));
        var lockedSource = locked.Single(tag => tag.Id == source.Id);
        var lockedTarget = locked.Single(tag => tag.Id == target.Id);
        Result merged;
        using (var recorder = new NpgsqlCommandRecorder())
        {
            recorder.Clear();
            merged = await scope.FileTagWriter.MergeByTagAsync(source.Id, target.Id, mergedAt);
            Assert.Multiple(() =>
            {
                Assert.That(recorder.Statements, Has.Count.EqualTo(1), merged.ToString());
                Assert.That(recorder.UpdateTargets, Is.EqualTo(new[] { "FILE_TAGS" }));
                Assert.That(recorder.Queries, Is.Empty);
            });
        }

        FolderRepositoryAssertions.AssertSuccess(merged);
        var inScopeRows = await data!.ReadFileTagsInScopeAsync(scope, firstFile.Id);
        var inScopeSecond = await data!.ReadFileTagsInScopeAsync(scope, secondFile.Id);
        var inScopeThird = await data!.ReadFileTagsInScopeAsync(scope, thirdFile.Id);
        var inScopeFourth = await data!.ReadFileTagsInScopeAsync(scope, fourthFile.Id);
        var inScopeSource = await data!.ReadTagInScopeAsync(scope, source.Id);
        var inScopeTarget = await data!.ReadTagInScopeAsync(scope, target.Id);
        await using var readerSql = await database.OpenConnectionAsync();
        var readerRows = await data!.ReadFileTagsAsync(readerSql);
        var readerSource = await data!.ReadTagAsync(readerSql, source.Id);
        Assert.Multiple(() =>
        {
            Assert.That(
                scope.Context.ChangeTracker.Entries().Any(entry => entry.Entity is FileTagEntity), Is.False);
            Assert.That(inScopeRows.Single(row => row.Id == firstSourceLink.Id).TagId, Is.EqualTo(target.Id));
            Assert.That(inScopeRows.Single(row => row.Id == firstSourceLink.Id).DeletedAt, Is.Null);
            Assert.That(inScopeSecond.Single(row => row.Id == secondSourceLink.Id).TagId, Is.EqualTo(target.Id));
            Assert.That(inScopeThird.Single(row => row.Id == thirdSourceLink.Id).DeletedAt, Is.EqualTo(mergedAt));
            Assert.That(inScopeThird.Single(row => row.Id == thirdTargetLink.Id).DeletedAt, Is.Null);
            Assert.That(inScopeFourth.Single(row => row.Id == fourthTargetLink.Id).DeletedAt, Is.Null);
            Assert.That(inScopeSource.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Active)));
            Assert.That(inScopeSource.AutoTagKey, Is.EqualTo(TagRepositoryTestData.ImageKey));
            Assert.That(inScopeTarget.AutoTagKey, Is.EqualTo(TagRepositoryTestData.CodeKey));
            Assert.That(readerRows, Is.EqualTo(rowsBefore));
            Assert.That(readerSource.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Active)));
        });

        FolderRepositoryAssertions.AssertSuccess(lockedSource.MergeInto(lockedTarget, mergedAt));
        FolderRepositoryAssertions.AssertSuccess(
            await scope.TagWriter.UpdateAsync(lockedSource, expectedVersion: 5));
        FolderRepositoryAssertions.AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());
        await transaction.CommitAsync();

        var rowsAfter = await data!.ReadFileTagsAsync(sql);
        var sourceAfter = await data!.ReadTagAsync(sql, source.Id);
        var targetAfter = await data!.ReadTagAsync(sql, target.Id);
        var filesAfter = new[]
        {
            await data!.ReadFileVersionAsync(sql, firstFile.Id),
            await data!.ReadFileVersionAsync(sql, secondFile.Id),
            await data!.ReadFileVersionAsync(sql, thirdFile.Id),
            await data!.ReadFileVersionAsync(sql, fourthFile.Id),
        };
        Assert.Multiple(() =>
        {
            Assert.That(rowsAfter, Has.Count.EqualTo(rowsBefore.Count));
            Assert.That(
                rowsAfter.Single(row => row.Id == firstSourceLink.Id),
                Is.EqualTo(rowsBefore.Single(row => row.Id == firstSourceLink.Id) with { TagId = target.Id }));
            Assert.That(
                rowsAfter.Single(row => row.Id == secondSourceLink.Id),
                Is.EqualTo(rowsBefore.Single(row => row.Id == secondSourceLink.Id) with { TagId = target.Id }));
            Assert.That(
                rowsAfter.Single(row => row.Id == thirdSourceLink.Id),
                Is.EqualTo(rowsBefore.Single(row => row.Id == thirdSourceLink.Id) with { DeletedAt = mergedAt }));
            Assert.That(
                rowsAfter.Single(row => row.Id == thirdTargetLink.Id),
                Is.EqualTo(rowsBefore.Single(row => row.Id == thirdTargetLink.Id)));
            Assert.That(
                rowsAfter.Single(row => row.Id == fourthTargetLink.Id),
                Is.EqualTo(rowsBefore.Single(row => row.Id == fourthTargetLink.Id)));
            Assert.That(
                rowsAfter.Single(row => row.Id == firstHistoricalTarget.Id),
                Is.EqualTo(rowsBefore.Single(row => row.Id == firstHistoricalTarget.Id)));
            Assert.That(
                rowsAfter.Single(row => row.Id == thirdHistoricalSource.Id),
                Is.EqualTo(rowsBefore.Single(row => row.Id == thirdHistoricalSource.Id)));
            Assert.That(
                rowsAfter.Single(row => row.Id == thirdOtherLink.Id),
                Is.EqualTo(rowsBefore.Single(row => row.Id == thirdOtherLink.Id)));
            Assert.That(sourceAfter, Is.EqualTo(sourceBefore with
            {
                Status = FolderRepositoryTestDatabase.ToLabel(TagStatus.Deleted),
                Version = 6,
                DeletedAt = mergedAt,
                UpdatedAt = mergedAt,
            }));
            Assert.That(targetAfter, Is.EqualTo(targetBefore));
            Assert.That(filesAfter, Is.EqualTo(filesBefore));
            Assert.That(
                new[] { firstFile.Id, secondFile.Id, thirdFile.Id, fourthFile.Id }
                    .Select(fileId => rowsAfter.Count(row => row.FileId == fileId
                        && row.TagId == target.Id
                        && row.DeletedAt is null)),
                Is.EqualTo(new[] { 1, 1, 1, 1 }));
        });
    }

    [Test]
    public async Task MergeByTagAsync_RP_56_DB_07_WithTwoSourcesInSameFile_ShouldRemoveDuplicateOnSecondCall()
    {
        var seededAt = FolderRepositoryTestDatabase.CreatedAt;
        var firstSource = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId, "T1", id: 1, createdAt: seededAt, updatedAt: seededAt);
        var secondSource = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId, "T2", id: 2, createdAt: seededAt, updatedAt: seededAt);
        var target = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId, "U", version: 4, id: 3, createdAt: seededAt, updatedAt: seededAt);
        var file = await database!.InsertFileAsync(database.MountId, null, "File", version: 4);
        var firstLink = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            file.Id,
            firstSource.Id,
            createdByUserId: FolderRepositoryTestDatabase.UserId,
            createdAt: seededAt.AddMinutes(1));
        var secondLink = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            file.Id,
            secondSource.Id,
            createdByUserId: null,
            createdAt: seededAt.AddMinutes(2));
        var firstDeletedAt = seededAt.AddHours(1);
        var secondDeletedAt = firstDeletedAt.AddMinutes(10);
        await using var sql = await database.OpenConnectionAsync();
        var fileBefore = await data!.ReadFileVersionAsync(sql, file.Id);
        var firstLinkBefore = await data!.ReadFileTagAsync(sql, firstLink.Id);
        var secondLinkBefore = await data!.ReadFileTagAsync(sql, secondLink.Id);
        await using var scope = database.CreateScope();
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();
        var locked = FolderRepositoryAssertions.RequireSuccess(
            await scope.Tags.ReadForUpdateAsync(
                FolderRepositoryTestDatabase.SpaceId,
                [firstSource.PublicId, secondSource.PublicId, target.PublicId]));
        var lockedFirst = locked.Single(tag => tag.Id == firstSource.Id);
        var lockedSecond = locked.Single(tag => tag.Id == secondSource.Id);
        var lockedTarget = locked.Single(tag => tag.Id == target.Id);

        FolderRepositoryAssertions.AssertSuccess(
            await scope.FileTagWriter.MergeByTagAsync(firstSource.Id, target.Id, firstDeletedAt));
        FolderRepositoryAssertions.AssertSuccess(lockedFirst.MergeInto(lockedTarget, firstDeletedAt));
        FolderRepositoryAssertions.AssertSuccess(
            await scope.TagWriter.UpdateAsync(lockedFirst, expectedVersion: 1));
        FolderRepositoryAssertions.AssertSuccess(
            await scope.FileTagWriter.MergeByTagAsync(secondSource.Id, target.Id, secondDeletedAt));
        FolderRepositoryAssertions.AssertSuccess(lockedSecond.MergeInto(lockedTarget, secondDeletedAt));
        FolderRepositoryAssertions.AssertSuccess(
            await scope.TagWriter.UpdateAsync(lockedSecond, expectedVersion: 1));
        FolderRepositoryAssertions.AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());
        await transaction.CommitAsync();

        var rows = await data!.ReadFileTagsAsync(sql, file.Id);
        var liveTargetLinks = rows.Where(row => row.TagId == target.Id && row.DeletedAt is null).ToArray();
        var storedFirst = await data!.ReadTagAsync(sql, firstSource.Id);
        var storedSecond = await data!.ReadTagAsync(sql, secondSource.Id);
        var storedFile = await data!.ReadFileVersionAsync(sql, file.Id);
        Assert.Multiple(() =>
        {
            Assert.That(liveTargetLinks, Has.Length.EqualTo(1));
            Assert.That(liveTargetLinks[0].Id, Is.EqualTo(firstLink.Id));
            Assert.That(liveTargetLinks[0].CreatedByUserId, Is.EqualTo(firstLinkBefore.CreatedByUserId));
            Assert.That(liveTargetLinks[0].CreatedAt, Is.EqualTo(firstLinkBefore.CreatedAt));
            Assert.That(
                rows.Single(row => row.Id == secondLink.Id),
                Is.EqualTo(secondLinkBefore with { DeletedAt = secondDeletedAt }));
            Assert.That(rows.Single(row => row.Id == firstLink.Id).TagId, Is.EqualTo(target.Id));
            Assert.That(storedFirst.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Deleted)));
            Assert.That(storedSecond.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Deleted)));
            Assert.That(storedFirst.Version, Is.EqualTo(2));
            Assert.That(storedSecond.Version, Is.EqualTo(2));
            Assert.That(storedFile, Is.EqualTo(fileBefore));
        });
    }

    [Test]
    public async Task MergeByTagAsync_RP_56_DB_08_WhenExecutorFails_ShouldRestoreTagsLinksAndFiles()
    {
        var source = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Source",
            createdByUserId: null,
            autoTagKey: TagRepositoryTestData.CodeKey,
            version: 5,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        var target = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Target",
            version: 8,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        var firstFile = await database!.InsertFileAsync(database.MountId, null, "F1", version: 2);
        var secondFile = await database!.InsertFileAsync(database.MountId, null, "F2", version: 3);
        var firstSourceLink = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            firstFile.Id,
            source.Id,
            createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(1));
        var secondSourceLink = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            secondFile.Id,
            source.Id,
            createdByUserId: null,
            createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(2));
        var secondTargetLink = await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            secondFile.Id,
            target.Id,
            createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(3));
        var mergedAt = FolderRepositoryTestDatabase.UpdatedAt.AddHours(1);
        await using var sql = await database.OpenConnectionAsync();
        var sourceBefore = await data!.ReadTagAsync(sql, source.Id);
        var targetBefore = await data!.ReadTagAsync(sql, target.Id);
        var linksBefore = await data!.ReadFileTagsAsync(sql);
        var firstFileBefore = await data!.ReadFileVersionAsync(sql, firstFile.Id);
        var secondFileBefore = await data!.ReadFileVersionAsync(sql, secondFile.Id);
        await using var scope = database.CreateScope();

        var executed = await scope.Executor.ExecuteAsync(async cancellationToken =>
        {
            var locked = FolderRepositoryAssertions.RequireSuccess(
                await scope.Tags.ReadForUpdateAsync(
                    FolderRepositoryTestDatabase.SpaceId, [source.PublicId, target.PublicId], cancellationToken));
            var lockedSource = locked.Single(tag => tag.Id == source.Id);
            var lockedTarget = locked.Single(tag => tag.Id == target.Id);
            FolderRepositoryAssertions.AssertSuccess(
                await scope.FileTagWriter.MergeByTagAsync(source.Id, target.Id, mergedAt, cancellationToken));
            FolderRepositoryAssertions.AssertSuccess(lockedSource.MergeInto(lockedTarget, mergedAt));
            FolderRepositoryAssertions.AssertSuccess(
                await scope.TagWriter.UpdateAsync(lockedSource, expectedVersion: 5, cancellationToken));
            FolderRepositoryAssertions.AssertSuccess(
                await scope.UnitOfWork.SaveChangesAsync(cancellationToken));
            FolderRepositoryAssertions.AssertSuccess(
                await scope.TagWriter.UpdateAsync(lockedTarget, expectedVersion: 8, cancellationToken));
            FolderRepositoryAssertions.AssertSuccess(
                await scope.UnitOfWork.SaveChangesAsync(cancellationToken));

            var sourceRow = await data!.ReadTagInScopeAsync(scope, source.Id, cancellationToken);
            var targetRow = await data!.ReadTagInScopeAsync(scope, target.Id, cancellationToken);
            var firstRows = await data!.ReadFileTagsInScopeAsync(scope, firstFile.Id, cancellationToken);
            var secondRows = await data!.ReadFileTagsInScopeAsync(scope, secondFile.Id, cancellationToken);
            var firstFileRow = await data!.ReadFileVersionInScopeAsync(scope, firstFile.Id, cancellationToken);
            var secondFileRow = await data!.ReadFileVersionInScopeAsync(scope, secondFile.Id, cancellationToken);
            Assert.Multiple(() =>
            {
                Assert.That(sourceRow.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Deleted)));
                Assert.That(sourceRow.AutoTagKey, Is.Null);
                Assert.That(targetRow.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Active)));
                Assert.That(targetRow.AutoTagKey, Is.EqualTo(TagRepositoryTestData.CodeKey));
                Assert.That(firstRows.Single().TagId, Is.EqualTo(target.Id));
                Assert.That(secondRows.Single(row => row.Id == secondSourceLink.Id).DeletedAt, Is.EqualTo(mergedAt));
                Assert.That(secondRows.Single(row => row.Id == secondTargetLink.Id).DeletedAt, Is.Null);
                Assert.That(firstFileRow, Is.EqualTo(firstFileBefore));
                Assert.That(secondFileRow, Is.EqualTo(secondFileBefore));
            });
            return Result.Fail("Intentional rollback");
        });

        Assert.That(executed.IsFailed, Is.True);
        var sourceAfter = await data!.ReadTagAsync(sql, source.Id);
        var targetAfter = await data!.ReadTagAsync(sql, target.Id);
        var linksAfter = await data!.ReadFileTagsAsync(sql);
        var firstFileAfter = await data!.ReadFileVersionAsync(sql, firstFile.Id);
        var secondFileAfter = await data!.ReadFileVersionAsync(sql, secondFile.Id);
        Assert.Multiple(() =>
        {
            Assert.That(sourceAfter, Is.EqualTo(sourceBefore));
            Assert.That(targetAfter, Is.EqualTo(targetBefore));
            Assert.That(linksAfter, Is.EqualTo(linksBefore));
            Assert.That(linksAfter.Select(row => row.Id), Is.EquivalentTo(new[]
            {
                firstSourceLink.Id,
                secondSourceLink.Id,
                secondTargetLink.Id,
            }));
            Assert.That(firstFileAfter, Is.EqualTo(firstFileBefore));
            Assert.That(secondFileAfter, Is.EqualTo(secondFileBefore));
        });
    }

    [Test]
    public async Task MergeByTagAsync_RP_56_DB_09_WithOnlyRemovedSourceLinks_ShouldLeaveHistoryAndTargetLinks()
    {
        var source = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "Source");
        var target = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "Target");
        var firstFile = await database!.InsertFileAsync(database.MountId, null, "F1", version: 2);
        var secondFile = await database!.InsertFileAsync(database.OtherMountId, null, "F2", version: 3);
        await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            firstFile.Id,
            source.Id,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            deletedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(10));
        await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.OtherMountId,
            secondFile.Id,
            source.Id,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            deletedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(11));
        await data!.InsertFileTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            firstFile.Id,
            target.Id,
            createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(5));
        var mergedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        await using var sql = await database.OpenConnectionAsync();
        var rowsBefore = await data!.ReadFileTagsAsync(sql);
        var firstFileBefore = await data!.ReadFileVersionAsync(sql, firstFile.Id);
        var secondFileBefore = await data!.ReadFileVersionAsync(sql, secondFile.Id);
        await using var scope = database.CreateScope();
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();
        FolderRepositoryAssertions.AssertSuccess(
            await scope.Tags.ReadForUpdateAsync(
                FolderRepositoryTestDatabase.SpaceId, [source.PublicId, target.PublicId]));

        FolderRepositoryAssertions.AssertSuccess(
            await scope.FileTagWriter.MergeByTagAsync(source.Id, target.Id, mergedAt));
        await transaction.CommitAsync();

        var rowsAfter = await data!.ReadFileTagsAsync(sql);
        var firstFileAfter = await data!.ReadFileVersionAsync(sql, firstFile.Id);
        var secondFileAfter = await data!.ReadFileVersionAsync(sql, secondFile.Id);
        Assert.Multiple(() =>
        {
            Assert.That(rowsAfter, Is.EqualTo(rowsBefore));
            Assert.That(firstFileAfter, Is.EqualTo(firstFileBefore));
            Assert.That(secondFileAfter, Is.EqualTo(secondFileBefore));
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task BulkOperation_WithCancelledToken_ShouldPropagateCancellationWithoutStatement(bool merge)
    {
        var source = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "Source");
        var target = await data.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "Target");
        await using var scope = database!.CreateScope();
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var recorder = new NpgsqlCommandRecorder();
        Func<Task<Result>> operation = merge
            ? () => scope.FileTagWriter.MergeByTagAsync(
                source.Id, target.Id, FolderRepositoryTestDatabase.UpdatedAt, cancellation.Token)
            : () => scope.FileTagWriter.RemoveByTagAsync(
                source.Id, FolderRepositoryTestDatabase.UpdatedAt, cancellation.Token);

        var thrown = Assert.CatchAsync<OperationCanceledException>(async () => await operation());

        Assert.Multiple(() =>
        {
            Assert.That(thrown, Is.Not.Null);
            Assert.That(recorder.Statements, Is.Empty);
        });
        await transaction.RollbackAsync();
    }
}
