using CloudSharp.Core.Domain.DirectoryEntries;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Contents;

/// <summary>RP-34 IContentNameConflictReader.ExistsAsync의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Category("Integration")]
[Category("FolderRepositoryContract")]
[NonParallelizable]
[Explicit]
public sealed class ContentNameConflictReaderIntegrationTests
{
    private FolderRepositoryTestDatabase? database;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        database = new FolderRepositoryTestDatabase("cloudsharp_content_name_conflict_tests");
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
    public async Task ExistsAsync_RP_34_DB_01_ShouldReturnTrueOnlyForNamesHeldByLiveEntries()
    {
        var mountId = database!.MountId;
        var parent = await database.InsertFolderAsync(mountId, null, "Parent");
        await database.InsertFileAsync(mountId, parent.Id, "Active file", "ACTIVE-FILE");
        await database.InsertFolderAsync(mountId, parent.Id, "Trashing folder", "TRASHING-FOLDER",
            status: ContentLifecycleStatus.Trashing);
        await database.InsertFileAsync(mountId, parent.Id, "Restoring file", "RESTORING-FILE",
            status: ContentLifecycleStatus.Restoring);
        await database.InsertFolderAsync(mountId, parent.Id, "Trashed folder", "TRASHED-FOLDER",
            status: ContentLifecycleStatus.Trashed);
        await database.InsertFolderAsync(mountId, parent.Id, "Purging folder", "PURGING-FOLDER",
            status: ContentLifecycleStatus.Purging);
        await database.InsertFolderAsync(mountId, parent.Id, "Purged folder", "PURGED-FOLDER",
            status: ContentLifecycleStatus.Purged);
        await using var scope = database.CreateScope();

        var held = new[] { "ACTIVE-FILE", "TRASHING-FOLDER", "RESTORING-FILE" };
        var free = new[] { "TRASHED-FOLDER", "PURGING-FOLDER", "PURGED-FOLDER" };

        foreach (var normalizedName in held.Concat(free))
        {
            var exists = FolderRepositoryAssertions.RequireSuccess(
                await scope.NameConflicts.ExistsAsync(mountId, parent.Id, normalizedName, null));
            Assert.That(exists, Is.EqualTo(held.Contains(normalizedName)), normalizedName);
        }
    }

    [Test]
    public async Task ExistsAsync_RP_34_DB_02_ShouldSeparateRootAndEachParentNameSpaces()
    {
        var mountId = database!.MountId;
        await database.InsertFolderAsync(mountId, null, "Root name", "ROOT-NAME");
        var parent = await database.InsertFolderAsync(mountId, null, "P");
        await database.InsertFolderAsync(mountId, parent.Id, "Child name", "CHILD-NAME");
        var emptyParent = await database.InsertFolderAsync(mountId, null, "Q");
        await database.InsertFolderAsync(database.OtherMountId, null, "Foreign name", "FOREIGN-NAME");
        await using var scope = database.CreateScope();

        var expectations = new (long? ParentFolderId, string NormalizedName, bool Expected)[]
        {
            (null, "ROOT-NAME", true),
            (parent.Id, "CHILD-NAME", true),
            (null, "CHILD-NAME", false),
            (null, "FOREIGN-NAME", false),
            (parent.Id, "ROOT-NAME", false),
            (emptyParent.Id, "CHILD-NAME", false),
        };

        foreach (var expectation in expectations)
        {
            var exists = FolderRepositoryAssertions.RequireSuccess(await scope.NameConflicts.ExistsAsync(
                mountId, expectation.ParentFolderId, expectation.NormalizedName, null));
            Assert.That(exists, Is.EqualTo(expectation.Expected),
                $"parent={expectation.ParentFolderId?.ToString() ?? "root"} name={expectation.NormalizedName}");
        }
    }

    [TestCase(ExcludedEntry.None)]
    [TestCase(ExcludedEntry.Occupant)]
    [TestCase(ExcludedEntry.Neighbour)]
    public async Task ExistsAsync_RP_34_DB_03_WithExcludedEntry_ShouldExcludeOnlyTheOccupantItself(ExcludedEntry excluded)
    {
        var mountId = database!.MountId;
        var parent = await database.InsertFolderAsync(mountId, null, "Parent");
        var occupant = await database.InsertFileAsync(mountId, parent.Id, "Report", "REPORT");
        var neighbour = await database.InsertFolderAsync(mountId, parent.Id, "Summary", "SUMMARY");
        long? excludedEntryId = excluded switch
        {
            ExcludedEntry.Occupant => occupant.Id,
            ExcludedEntry.Neighbour => neighbour.Id,
            _ => null,
        };
        await using var scope = database.CreateScope();

        var exists = FolderRepositoryAssertions.RequireSuccess(
            await scope.NameConflicts.ExistsAsync(mountId, parent.Id, "REPORT", excludedEntryId));

        Assert.That(exists, Is.EqualTo(excluded != ExcludedEntry.Occupant));
    }

    public enum ExcludedEntry
    {
        None,
        Occupant,
        Neighbour,
    }
}
