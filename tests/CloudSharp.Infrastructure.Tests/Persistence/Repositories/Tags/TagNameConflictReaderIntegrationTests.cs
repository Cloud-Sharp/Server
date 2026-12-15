using CloudSharp.Core.Domain.Tags;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Tags;

/// <summary>RP-52 ITagNameConflictReader.ExistsAsync의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Explicit]
[Category("Integration")]
[Category("TagRepositoryContract")]
[NonParallelizable]
public sealed class TagNameConflictReaderIntegrationTests
{
    private FolderRepositoryTestDatabase? database;
    private TagRepositoryTestData? data;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        TagRepositoryContractGate.EnsureEnabled();
        database = new FolderRepositoryTestDatabase("cloudsharp_tag_name_conflict_tests");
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
    public async Task ExistsAsync_RP_52_DB_01_WithExcludedTag_ShouldCountOnlyActiveSpaceOccupants()
    {
        var occupant = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "Report");
        var neighbour = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "Summary");
        await data.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId, "Report", status: TagStatus.Deleted);
        await using var scope = database!.CreateScope();
        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);

        var withoutExclusion = FolderRepositoryAssertions.RequireSuccess(
            await scope.TagNameConflicts.ExistsAsync(FolderRepositoryTestDatabase.SpaceId, "REPORT", null));
        var excludingNeighbour = FolderRepositoryAssertions.RequireSuccess(
            await scope.TagNameConflicts.ExistsAsync(FolderRepositoryTestDatabase.SpaceId, "REPORT", neighbour.Id));
        var excludingOccupant = FolderRepositoryAssertions.RequireSuccess(
            await scope.TagNameConflicts.ExistsAsync(FolderRepositoryTestDatabase.SpaceId, "REPORT", occupant.Id));

        Assert.Multiple(() =>
        {
            Assert.That(withoutExclusion, Is.True);
            Assert.That(excludingNeighbour, Is.True);
            Assert.That(excludingOccupant, Is.False);
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });
    }

    [Test]
    public async Task ExistsAsync_RP_52_DB_02_WithDeletedAndForeignOccupants_ShouldReturnFalse()
    {
        await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId, "Old", status: TagStatus.Deleted);
        await data.InsertTagAsync(FolderRepositoryTestDatabase.OtherSpaceId, "Old");
        await data.InsertTagAsync(FolderRepositoryTestDatabase.OtherSpaceId, "Other");
        await using var scope = database!.CreateScope();

        foreach (var normalizedName in new[] { "OLD", "OTHER", "FREE" })
        {
            var result = await scope.TagNameConflicts.ExistsAsync(
                FolderRepositoryTestDatabase.SpaceId, normalizedName, null);
            Assert.Multiple(() =>
            {
                FolderRepositoryAssertions.AssertSuccess(result);
                Assert.That(result.Value, Is.False, normalizedName);
            });
        }
    }

    [Test]
    public async Task ExistsAsync_RP_52_DB_03_BeforeAndAfterSaveAndCommit_ShouldSeeOwnWritesOnly()
    {
        var seeded = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Report",
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        var changedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        await using var writerScope = database!.CreateScope();
        await using var writerTransaction = await writerScope.Context.Database.BeginTransactionAsync();
        var locked = FolderRepositoryAssertions.RequireSuccess(
            await writerScope.Tags.ReadForUpdateAsync(FolderRepositoryTestDatabase.SpaceId, [seeded.PublicId])).Single();
        var observedVersion = locked.Version;
        await using var readerScope = database.CreateScope();

        await AssertNamesAsync(writerScope, reportExpected: true, draftExpected: false);
        await AssertNamesAsync(readerScope, reportExpected: true, draftExpected: false);

        FolderRepositoryAssertions.AssertSuccess(locked.Rename("Draft", changedAt));
        FolderRepositoryAssertions.AssertSuccess(await writerScope.TagWriter.UpdateAsync(locked, observedVersion));
        await AssertNamesAsync(writerScope, reportExpected: true, draftExpected: false);
        await AssertNamesAsync(readerScope, reportExpected: true, draftExpected: false);

        FolderRepositoryAssertions.AssertSuccess(await writerScope.UnitOfWork.SaveChangesAsync());
        await AssertNamesAsync(writerScope, reportExpected: false, draftExpected: true);
        await AssertNamesAsync(readerScope, reportExpected: true, draftExpected: false);

        await writerTransaction.CommitAsync();

        await AssertNamesAsync(readerScope, reportExpected: false, draftExpected: true);
    }

    [Test]
    public async Task ExistsAsync_RP_52_DB_03_ReaderOnlyCompanion_ShouldPreserveTransactionVisibility()
    {
        var seeded = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Report",
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        var changedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        await using var writerScope = database!.CreateScope();
        await using var writerTransaction = await writerScope.Context.Database.BeginTransactionAsync();
        var locked = FolderRepositoryAssertions.RequireSuccess(
            await writerScope.Tags.ReadForUpdateAsync(FolderRepositoryTestDatabase.SpaceId, [seeded.PublicId])).Single();
        var observedVersion = locked.Version;
        await using var readerScope = database.CreateScope();

        await AssertNamesAsync(writerScope, reportExpected: true, draftExpected: false);
        await AssertNamesAsync(readerScope, reportExpected: true, draftExpected: false);

        FolderRepositoryAssertions.AssertSuccess(locked.Rename("Draft", changedAt));
        await AssertNamesAsync(writerScope, reportExpected: true, draftExpected: false);
        await AssertNamesAsync(readerScope, reportExpected: true, draftExpected: false);

        Assert.That(await data.UpdateTagInScopeAsync(writerScope, locked, observedVersion), Is.EqualTo(1));
        await AssertNamesAsync(writerScope, reportExpected: false, draftExpected: true);
        await AssertNamesAsync(readerScope, reportExpected: true, draftExpected: false);

        await writerTransaction.CommitAsync();

        await AssertNamesAsync(readerScope, reportExpected: false, draftExpected: true);
    }

    private static async Task AssertNamesAsync(
        FolderRepositoryScope scope,
        bool reportExpected,
        bool draftExpected)
    {
        var report = FolderRepositoryAssertions.RequireSuccess(
            await scope.TagNameConflicts.ExistsAsync(FolderRepositoryTestDatabase.SpaceId, "REPORT", null));
        var draft = FolderRepositoryAssertions.RequireSuccess(
            await scope.TagNameConflicts.ExistsAsync(FolderRepositoryTestDatabase.SpaceId, "DRAFT", null));
        Assert.Multiple(() =>
        {
            Assert.That(report, Is.EqualTo(reportExpected));
            Assert.That(draft, Is.EqualTo(draftExpected));
        });
    }
}
