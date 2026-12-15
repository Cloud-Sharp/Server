using System.Text.Json.Nodes;
using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Core.UseCases.Contents;
using CloudSharp.Core.UseCases.Contents.Listings;
using CloudSharp.Core.UseCases.Contents.Searches;
using CloudSharp.Infrastructure.Tests.Persistence.Repositories.Tags;
using Dapper;
using FluentResults;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Contents;

/// <summary>RP-47 IContentSearchReader.ReadAsync의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Explicit]
[Category("Integration")]
[Category("ContentRepositoryContract")]
[NonParallelizable]
public sealed class ContentSearchReaderIntegrationTests
{
    private FolderRepositoryTestDatabase? database;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        ContentRepositoryContractGate.EnsureEnabled();
        database = new FolderRepositoryTestDatabase("cloudsharp_content_search_reader_tests");
        await database.StartAsync();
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
    public async Task ReadAsync_RP_47_DB_01_ShouldRestrictResultsToTheAuthorizedMountSet()
    {
        var createdAt = FolderRepositoryTestDatabase.CreatedAt;
        var m = database!.MountId;
        var n = database.OtherMountId;
        var mountH = await ContentRepositoryTestData.InsertMountAsync(database, FolderRepositoryTestDatabase.SpaceId, "Mount H");
        var mReport = await database.InsertFileAsync(m, null, "Report", updatedAt: createdAt.AddMinutes(1));
        var nReport = await database.InsertFileAsync(n, null, "Report", updatedAt: createdAt.AddMinutes(3));
        var hReport = await database.InsertFileAsync(mountH, null, "Report", updatedAt: createdAt.AddMinutes(4));
        await database.InsertFileAsync(mountH, null, "Report2", updatedAt: createdAt);
        var xReport = await database.InsertFileAsync(database.ForeignMountId, null, "Report", updatedAt: createdAt.AddMinutes(5));
        await database.InsertFileAsync(database.ForeignMountId, null, "Report2", updatedAt: createdAt);
        await ContentRepositoryTestData.UpdateMountStatusAsync(
            database, n, "ARCHIVED", createdAt.AddMinutes(6));
        await using var scope = database.CreateScope();
        var criteria = ContentRepositoryTestData.Criteria(
            text: "report", sort: ContentSearchSort.UpdatedAt, descending: true);

        var onlyM = await CollectSearchAsync(scope, new[] { m }, criteria, 1);
        var mAndN = await CollectSearchAsync(scope, new[] { m, n }, criteria, 1);
        var mAndNAndX = await CollectSearchAsync(scope, new[] { m, n, database.ForeignMountId }, criteria, 1);
        var onlyX = FolderRepositoryAssertions.RequireSuccess(
            await SearchAsync(scope, new[] { database.ForeignMountId }, criteria, null, 1));

        Assert.Multiple(() =>
        {
            Assert.That(ContentRepositoryAssertions.Ids(onlyM), Is.EqualTo(new[] { mReport.Id }));
            Assert.That(ContentRepositoryAssertions.Ids(mAndN), Is.EqualTo(new[] { nReport.Id, mReport.Id }));
            Assert.That(ContentRepositoryAssertions.Ids(mAndNAndX), Is.EqualTo(new[] { nReport.Id, mReport.Id }));
            Assert.That(mAndN[0].Items.Single().MountId, Is.EqualTo(n));
            Assert.That(mAndN[1].Items.Single().MountId, Is.EqualTo(m));
            Assert.That(mAndN[^1].NextCursor, Is.Null);
            Assert.That(ContentRepositoryAssertions.Ids(mAndNAndX), Has.No.Member(hReport.Id));
            Assert.That(ContentRepositoryAssertions.Ids(mAndNAndX), Has.No.Member(xReport.Id));
            ContentRepositoryAssertions.AssertEmpty(onlyX);
        });
    }

    [Test]
    public async Task ReadAsync_RP_47_DB_02_ShouldCarryBothParentIdAndParentPublicId()
    {
        var createdAt = FolderRepositoryTestDatabase.CreatedAt;
        var m = database!.MountId;
        var n = database.OtherMountId;
        var topDoc = await database.InsertFolderAsync(m, null, "TopDoc");
        var rootDoc = await database.InsertFileAsync(m, null, "RootDoc");
        var p = await database.InsertFolderAsync(m, topDoc.Id, "P");
        var docs = await database.InsertFolderAsync(m, p.Id, "Docs", createdAt: createdAt, updatedAt: createdAt.Microsecond(5));
        var releasedAt = createdAt.AddMinutes(5);
        var photo = await database.InsertFileAsync(
            m, p.Id, "Photo.jpg",
            normalizedName: "PHOTO.JPG",
            scanStatus: FileScanStatus.Malicious,
            sizeBytes: 4294967296,
            mimeType: "image/jpeg",
            malwareReleasedAt: releasedAt,
            createdAt: createdAt.Microsecond(1),
            updatedAt: createdAt.Microsecond(6));
        var empty = await database.InsertFileAsync(
            m, p.Id, "Empty",
            scanStatus: FileScanStatus.Skipped,
            sizeBytes: 0,
            mimeType: null,
            malwareReleasedAt: null,
            createdAt: createdAt.Microsecond(2),
            updatedAt: createdAt.Microsecond(7));
        var p2 = await database.InsertFolderAsync(n, null, "P2");
        var nDocs = await database.InsertFolderAsync(n, p2.Id, "Docs");
        await using var scope = database.CreateScope();

        var mDocPage = FolderRepositoryAssertions.RequireSuccess(
            await SearchAsync(scope, new[] { m }, ContentRepositoryTestData.Criteria(text: "doc"), null, 50));
        var mPhotoPage = FolderRepositoryAssertions.RequireSuccess(
            await SearchAsync(scope, new[] { m }, ContentRepositoryTestData.Criteria(text: "photo"), null, 50));
        var mEmptyPage = FolderRepositoryAssertions.RequireSuccess(
            await SearchAsync(scope, new[] { m }, ContentRepositoryTestData.Criteria(text: "empty"), null, 50));
        var nDocPage = FolderRepositoryAssertions.RequireSuccess(
            await SearchAsync(scope, new[] { n }, ContentRepositoryTestData.Criteria(text: "doc"), null, 50));

        await using var sql = await database.OpenConnectionAsync();
        var topDocRow = await FolderRepositoryAssertions.ReadEntryAsync(sql, topDoc.Id);
        var rootDocRow = await FolderRepositoryAssertions.ReadEntryAsync(sql, rootDoc.Id);
        var docsRow = await FolderRepositoryAssertions.ReadEntryAsync(sql, docs.Id);
        var photoRow = await FolderRepositoryAssertions.ReadEntryAsync(sql, photo.Id);
        var emptyRow = await FolderRepositoryAssertions.ReadEntryAsync(sql, empty.Id);
        var nDocsRow = await FolderRepositoryAssertions.ReadEntryAsync(sql, nDocs.Id);

        var topDocSnap = ContentRepositoryTestData.SingleByName(mDocPage, "TopDoc");
        var rootDocSnap = ContentRepositoryTestData.SingleByName(mDocPage, "RootDoc");
        var docsSnap = ContentRepositoryTestData.SingleByName(mDocPage, "Docs");
        var photoSnap = ContentRepositoryTestData.SingleByName(mPhotoPage, "Photo.jpg");
        var emptySnap = ContentRepositoryTestData.SingleByName(mEmptyPage, "Empty");
        var nDocsSnap = ContentRepositoryTestData.SingleByName(nDocPage, "Docs");

        Assert.Multiple(() =>
        {
            Assert.That(topDocSnap, Is.TypeOf<FolderEntryReadSnapshot>());
            Assert.That(rootDocSnap, Is.TypeOf<FileEntryReadSnapshot>());
            Assert.That(docsSnap, Is.TypeOf<FolderEntryReadSnapshot>());
            Assert.That(photoSnap, Is.TypeOf<FileEntryReadSnapshot>());
            Assert.That(emptySnap, Is.TypeOf<FileEntryReadSnapshot>());
            Assert.That(nDocsSnap, Is.TypeOf<FolderEntryReadSnapshot>());
            Assert.That(topDocSnap.ParentFolderId, Is.Null);
            Assert.That(topDocSnap.ParentFolderPublicId, Is.Null);
            Assert.That(rootDocSnap.ParentFolderId, Is.Null);
            Assert.That(rootDocSnap.ParentFolderPublicId, Is.Null);
            Assert.That(docsSnap.ParentFolderId, Is.EqualTo(p.Id));
            Assert.That((Guid?)docsSnap.ParentFolderPublicId, Is.EqualTo(p.PublicId));
            Assert.That(nDocsSnap.ParentFolderId, Is.EqualTo(p2.Id));
            Assert.That((Guid?)nDocsSnap.ParentFolderPublicId, Is.EqualTo(p2.PublicId));
            Assert.That(photoSnap.ParentFolderId, Is.EqualTo(p.Id));
            Assert.That(emptySnap.ParentFolderId, Is.EqualTo(p.Id));
        });
        ContentRepositoryTestData.AssertSnapshotMatchesEntryRow(topDocSnap, topDocRow, null);
        ContentRepositoryTestData.AssertSnapshotMatchesEntryRow(rootDocSnap, rootDocRow, null);
        ContentRepositoryTestData.AssertSnapshotMatchesEntryRow(docsSnap, docsRow, p.PublicId);
        ContentRepositoryTestData.AssertSnapshotMatchesEntryRow(photoSnap, photoRow, p.PublicId);
        ContentRepositoryTestData.AssertSnapshotMatchesEntryRow(emptySnap, emptyRow, p.PublicId);
        ContentRepositoryTestData.AssertSnapshotMatchesEntryRow(nDocsSnap, nDocsRow, p2.PublicId);
        ContentRepositoryTestData.AssertFileSnapshotMatchesFileRow(
            (FileEntryReadSnapshot)photoSnap, await ContentRepositoryTestData.ReadFileContentRowAsync(sql, photo.Id));
        ContentRepositoryTestData.AssertFileSnapshotMatchesFileRow(
            (FileEntryReadSnapshot)emptySnap, await ContentRepositoryTestData.ReadFileContentRowAsync(sql, empty.Id));
    }

    [TestCase(ContentLifecycleStatus.Active)]
    [TestCase(ContentLifecycleStatus.Trashing)]
    public async Task ReadAsync_RP_47_DB_03_ShouldMatchOnlyTheRequestedLifecycleStatus(ContentLifecycleStatus lifecycle)
    {
        var m = database!.MountId;
        var ancestor = await database.InsertFolderAsync(m, null, "Ancestor", status: ContentLifecycleStatus.Trashing);
        var seeded = new Dictionary<ContentLifecycleStatus, (SeededEntry Folder, SeededEntry File)>();
        foreach (var status in Enum.GetValues<ContentLifecycleStatus>())
        {
            var folder = await database.InsertFolderAsync(m, ancestor.Id, $"Folder {status} Hit", status: status);
            var file = await database.InsertFileAsync(m, ancestor.Id, $"File {status} Hit", status: status);
            seeded[status] = (folder, file);
        }

        await using var scope = database.CreateScope();

        foreach (var type in new[] { ContentEntryTypeFilter.All, ContentEntryTypeFilter.File, ContentEntryTypeFilter.Folder })
        {
            var criteria = ContentRepositoryTestData.Criteria(
                text: "hit", type: type, lifecycleStatus: lifecycle, sort: ContentSearchSort.UpdatedAt, descending: true);
            var pages = await CollectSearchAsync(scope, new[] { m }, criteria, 1);
            var expectedIds = type switch
            {
                ContentEntryTypeFilter.All => new[] { seeded[lifecycle].Folder.Id, seeded[lifecycle].File.Id },
                ContentEntryTypeFilter.File => new[] { seeded[lifecycle].File.Id },
                _ => new[] { seeded[lifecycle].Folder.Id },
            };
            Assert.That(ContentRepositoryAssertions.Ids(pages), Is.EquivalentTo(expectedIds),
                $"lifecycle={lifecycle} type={type}");
            Assert.That(pages[^1].NextCursor, Is.Null);
        }
    }

    [TestCase("q3 보고서", new[] { "2026 Q3_보고서.PdF", "보고서 xq3z" })]
    [TestCase("보고서 Q3", new[] { "2026 Q3_보고서.PdF", "보고서 xq3z" })]
    [TestCase(".pdf", new[] { "2026 Q3_보고서.PdF" })]
    [TestCase("pDf", new[] { "2026 Q3_보고서.PdF" })]
    [TestCase("서", new[] { "2026 Q3_보고서.PdF", "보고서 xq3z", "보고서" })]
    public async Task ReadAsync_RP_47_DB_04_ShouldMatchOnlyNamesIncludingEveryTerm(string text, string[] expectedNames)
    {
        var m = database!.MountId;
        await database.InsertFileAsync(m, null, "2026 Q3_보고서.PdF");
        await database.InsertFileAsync(m, null, "Q3.txt");
        var notes = await database.InsertFileAsync(m, null, "notes.bin", mimeType: "application/pdf");
        await database.InsertFolderAsync(m, null, "보고서 xq3z");
        await database.InsertFolderAsync(m, null, "보고서");
        var tags = new TagRepositoryTestData(database);
        var pdfTag = await tags.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "PDF");
        await tags.InsertFileTagAsync(FolderRepositoryTestDatabase.SpaceId, m, notes.Id, pdfTag.Id);
        await using var scope = database.CreateScope();

        var page = FolderRepositoryAssertions.RequireSuccess(
            await SearchAsync(scope, new[] { m }, ContentRepositoryTestData.Criteria(text: text), null, 50));

        Assert.That(page.Items.Select(item => item.Name), Is.EquivalentTo(expectedNames), text);
        Assert.That(page.NextCursor, Is.Null);
    }

    [TestCaseSource(nameof(WildcardCases))]
    public async Task ReadAsync_RP_47_DB_05_ShouldTreatWildcardAndBackslashCharactersLiterally(string text, string? expectedName)
    {
        var m = await SeedWildcardNamesAsync();
        await using var scope = database!.CreateScope();

        var page = FolderRepositoryAssertions.RequireSuccess(
            await SearchAsync(scope, new[] { m }, ContentRepositoryTestData.Criteria(text: text), null, 50));

        if (expectedName is null)
        {
            ContentRepositoryAssertions.AssertEmpty(page);
            return;
        }

        Assert.Multiple(() =>
        {
            Assert.That(page.Items.Select(item => item.Name), Is.EqualTo(new[] { expectedName }), text);
            Assert.That(page.NextCursor, Is.Null);
        });
    }

    [Test]
    public async Task ReadAsync_RP_47_DB_06_ShouldRequireEveryTagByUserOrAutomaticLink()
    {
        var m = database!.MountId;
        var tags = new TagRepositoryTestData(database);
        var u = await tags.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "U");
        var v = await tags.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "V");
        var w = await tags.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "W");
        var createdAt = FolderRepositoryTestDatabase.CreatedAt;
        var f1 = await database.InsertFileAsync(m, null, "F1", updatedAt: createdAt.AddMinutes(1));
        var f2 = await database.InsertFileAsync(m, null, "F2", updatedAt: createdAt.AddMinutes(2));
        var f3 = await database.InsertFileAsync(m, null, "F3", updatedAt: createdAt.AddMinutes(3));
        var f4 = await database.InsertFileAsync(m, null, "F4", updatedAt: createdAt.AddMinutes(4));
        var f5 = await database.InsertFileAsync(m, null, "F5", updatedAt: createdAt.AddMinutes(5));
        var f6 = await database.InsertFileAsync(database.OtherMountId, null, "F6", updatedAt: createdAt.AddMinutes(6));
        await database.InsertFolderAsync(m, null, "Folder");

        var space = FolderRepositoryTestDatabase.SpaceId;
        await tags.InsertFileTagAsync(space, m, f1.Id, u.Id, createdByUserId: FolderRepositoryTestDatabase.UserId);
        await tags.InsertFileTagAsync(space, m, f1.Id, v.Id, createdByUserId: null);
        await tags.InsertFileTagAsync(space, m, f1.Id, u.Id, deletedAt: createdAt.AddHours(1));
        await tags.InsertFileTagAsync(space, m, f2.Id, u.Id);
        await tags.InsertFileTagAsync(space, m, f2.Id, v.Id);
        await tags.InsertFileTagAsync(space, m, f2.Id, w.Id);
        await tags.InsertFileTagAsync(space, m, f3.Id, u.Id);
        await tags.InsertFileTagAsync(space, m, f4.Id, v.Id);
        await tags.InsertFileTagAsync(space, m, f5.Id, u.Id);
        await tags.InsertFileTagAsync(space, m, f5.Id, v.Id, deletedAt: createdAt.AddHours(1));
        await tags.InsertFileTagAsync(space, database.OtherMountId, f6.Id, u.Id);
        await tags.InsertFileTagAsync(space, database.OtherMountId, f6.Id, v.Id);
        await using var scope = database.CreateScope();

        var tagIds = new[] { u.PublicId, v.PublicId };
        foreach (var type in new[] { ContentEntryTypeFilter.All, ContentEntryTypeFilter.File, ContentEntryTypeFilter.Folder })
        {
            var criteria = ContentRepositoryTestData.Criteria(
                tagPublicIds: tagIds, type: type, sort: ContentSearchSort.UpdatedAt, descending: true);
            var pages = await CollectSearchAsync(scope, new[] { m }, criteria, 1);
            if (type == ContentEntryTypeFilter.Folder)
            {
                Assert.That(pages, Has.Count.EqualTo(1));
                ContentRepositoryAssertions.AssertEmpty(pages[0]);
                continue;
            }

            Assert.Multiple(() =>
            {
                Assert.That(ContentRepositoryAssertions.Ids(pages), Is.EqualTo(new[] { f2.Id, f1.Id }), type.ToString());
                Assert.That(pages[^1].NextCursor, Is.Null);
            });
            ContentRepositoryAssertions.AssertNoDuplicateIds(pages);
        }
    }

    [Test]
    public async Task ReadAsync_RP_47_DB_07_ShouldRejectUnknownDeletedOrForeignTags()
    {
        var m = database!.MountId;
        var tags = new TagRepositoryTestData(database);
        var space = FolderRepositoryTestDatabase.SpaceId;
        var u = await tags.InsertTagAsync(space, "U");
        var d = await tags.InsertTagAsync(space, "D", status: TagStatus.Deleted);
        var x = await tags.InsertTagAsync(FolderRepositoryTestDatabase.OtherSpaceId, "U");
        var z = Guid.CreateVersion7();
        var f = await database.InsertFileAsync(m, null, "F");
        await tags.InsertFileTagAsync(space, m, f.Id, u.Id);
        await tags.InsertFileTagAsync(space, m, f.Id, d.Id);
        await using var scope = database.CreateScope();

        var onlyU = FolderRepositoryAssertions.RequireSuccess(await SearchAsync(
            scope, new[] { m }, ContentRepositoryTestData.Criteria(tagPublicIds: new[] { u.PublicId }), null, 50));
        var withDeleted = FolderRepositoryAssertions.RequireSuccess(await SearchAsync(
            scope, new[] { m }, ContentRepositoryTestData.Criteria(tagPublicIds: new[] { u.PublicId, d.PublicId }), null, 50));
        var withForeign = FolderRepositoryAssertions.RequireSuccess(await SearchAsync(
            scope, new[] { m }, ContentRepositoryTestData.Criteria(tagPublicIds: new[] { u.PublicId, x.PublicId }), null, 50));
        var withUnknown = FolderRepositoryAssertions.RequireSuccess(await SearchAsync(
            scope, new[] { m }, ContentRepositoryTestData.Criteria(tagPublicIds: new[] { u.PublicId, z }), null, 50));

        Assert.Multiple(() =>
        {
            Assert.That(onlyU.Items.Select(item => item.Id), Is.EqualTo(new[] { f.Id }));
            ContentRepositoryAssertions.AssertEmpty(withDeleted);
            ContentRepositoryAssertions.AssertEmpty(withForeign);
            ContentRepositoryAssertions.AssertEmpty(withUnknown);
        });
    }

    [Test]
    public async Task ReadAsync_RP_47_DB_08_ShouldCombineTextTagsAndLifecycle()
    {
        var m = database!.MountId;
        var tags = new TagRepositoryTestData(database);
        var space = FolderRepositoryTestDatabase.SpaceId;
        var u = await tags.InsertTagAsync(space, "U");
        var v = await tags.InsertTagAsync(space, "V");
        var red1 = await database.InsertFileAsync(m, null, "Red1");
        var red2 = await database.InsertFileAsync(m, null, "Red2");
        var blue = await database.InsertFileAsync(m, null, "Blue");
        var red3 = await database.InsertFileAsync(m, null, "Red3", status: ContentLifecycleStatus.Trashing);
        await database.InsertFolderAsync(m, null, "Red4");
        foreach (var file in new[] { red1, blue, red3 })
        {
            await tags.InsertFileTagAsync(space, m, file.Id, u.Id);
            await tags.InsertFileTagAsync(space, m, file.Id, v.Id);
        }

        await tags.InsertFileTagAsync(space, m, red2.Id, u.Id);
        await using var scope = database.CreateScope();

        var active = FolderRepositoryAssertions.RequireSuccess(await SearchAsync(
            scope, new[] { m },
            ContentRepositoryTestData.Criteria(
                text: "red", tagPublicIds: new[] { u.PublicId, v.PublicId },
                lifecycleStatus: ContentLifecycleStatus.Active),
            null, 50));
        var trashing = FolderRepositoryAssertions.RequireSuccess(await SearchAsync(
            scope, new[] { m },
            ContentRepositoryTestData.Criteria(
                text: "red", tagPublicIds: new[] { u.PublicId, v.PublicId },
                lifecycleStatus: ContentLifecycleStatus.Trashing),
            null, 50));

        Assert.Multiple(() =>
        {
            Assert.That(active.Items.Select(item => item.Id), Is.EqualTo(new[] { red1.Id }));
            Assert.That(active.NextCursor, Is.Null);
            Assert.That(trashing.Items.Select(item => item.Id), Is.EqualTo(new[] { red3.Id }));
            Assert.That(trashing.NextCursor, Is.Null);
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ReadAsync_RP_47_DB_09_ShouldOrderByMatchStageThenUpdatedAtThenPublicId(bool descending)
    {
        var m = database!.MountId;
        var n = database.OtherMountId;
        var createdAt = FolderRepositoryTestDatabase.CreatedAt;
        var p2 = await database.InsertFileAsync(
            n, null, "Blue Sky Log", publicId: ContentRepositoryTestData.PublicId(2), updatedAt: createdAt.AddMinutes(2));
        var e = await database.InsertFileAsync(
            m, null, "Blue Sky", publicId: ContentRepositoryTestData.PublicId(6), updatedAt: createdAt.AddMinutes(1));
        var p1 = await database.InsertFolderAsync(
            m, null, "Blue Sky Map", publicId: ContentRepositoryTestData.PublicId(1), updatedAt: createdAt.AddMinutes(2));
        var c3 = await database.InsertFileAsync(
            n, null, "xBlue Sky", publicId: ContentRepositoryTestData.PublicId(4), updatedAt: createdAt.AddMinutes(4));
        var c2 = await database.InsertFolderAsync(
            n, null, "Blue Big Sky", publicId: ContentRepositoryTestData.PublicId(3), updatedAt: createdAt.AddMinutes(4));
        var c1 = await database.InsertFileAsync(
            m, null, "Sky Blue", publicId: ContentRepositoryTestData.PublicId(5), updatedAt: createdAt.AddMinutes(3));
        await using var scope = database.CreateScope();
        var expected = new[] { e.Id, p2.Id, p1.Id, c3.Id, c2.Id, c1.Id };
        var criteria = ContentRepositoryTestData.Criteria(
            text: "blue sky", sort: ContentSearchSort.Relevance, descending: descending);

        foreach (var limit in new[] { 1, 2, 3 })
        {
            var pages = await CollectSearchAsync(scope, new[] { m, n }, criteria, limit);
            Assert.That(ContentRepositoryAssertions.Ids(pages), Is.EqualTo(expected),
                $"descending={descending} limit={limit}");
            AssertPageSizes(pages, limit);
            ContentRepositoryAssertions.AssertNoDuplicateIds(pages);
        }

        var limitTwo = await CollectSearchAsync(scope, new[] { m, n }, criteria, 2);
        Assert.Multiple(() =>
        {
            Assert.That(ContentRepositoryAssertions.Ids(limitTwo), Is.EqualTo(expected));
            Assert.That(limitTwo[^1].NextCursor, Is.Null);
        });
    }

    [TestCase(ContentChildrenSort.Name, false)]
    [TestCase(ContentChildrenSort.Name, true)]
    [TestCase(ContentChildrenSort.Size, false)]
    [TestCase(ContentChildrenSort.Size, true)]
    [TestCase(ContentChildrenSort.UpdatedAt, false)]
    [TestCase(ContentChildrenSort.UpdatedAt, true)]
    public async Task ReadAsync_RP_47_DB_10_ShouldShareTheListingOrderAcrossMounts(ContentChildrenSort sort, bool descending)
    {
        var scenario = await SeedSplitSixEntriesAsync();
        await using var scope = database!.CreateScope();
        var criteria = ContentRepositoryTestData.Criteria(
            text: "doc", sort: ToSearchSort(sort), descending: descending);
        var mounts = new[] { database.MountId, database.OtherMountId };

        var expectedAll = ContentRepositoryTestData.ExpectedSixEntryOrder(
            scenario, sort, descending, ContentEntryTypeFilter.All).Select(entry => entry.Id).ToArray();
        foreach (var limit in new[] { 1, 2, 3 })
        {
            var pages = await CollectSearchAsync(scope, mounts, criteria, limit);
            Assert.That(ContentRepositoryAssertions.Ids(pages), Is.EqualTo(expectedAll),
                $"sort={sort} descending={descending} limit={limit}");
            AssertPageSizes(pages, limit);
            ContentRepositoryAssertions.AssertNoDuplicateIds(pages);
        }

        foreach (var type in new[] { ContentEntryTypeFilter.Folder, ContentEntryTypeFilter.File })
        {
            var expected = ContentRepositoryTestData.ExpectedSixEntryOrder(scenario, sort, descending, type)
                .Select(entry => entry.Id).ToArray();
            var typedCriteria = ContentRepositoryTestData.Criteria(
                text: "doc", type: type, sort: ToSearchSort(sort), descending: descending);
            var pages = await CollectSearchAsync(scope, mounts, typedCriteria, 1);
            Assert.That(ContentRepositoryAssertions.Ids(pages), Is.EqualTo(expected),
                $"sort={sort} descending={descending} type={type}");
        }
    }

    [TestCase(EntryKind.File)]
    [TestCase(EntryKind.Folder)]
    public async Task ReadAsync_RP_47_DB_11_ShouldTieBreakEqualNormalizedNamesByPublicId(EntryKind kind)
    {
        var createdAt = FolderRepositoryTestDatabase.CreatedAt;
        var m = database!.MountId;
        var n = database.OtherMountId;
        var p = await database.InsertFolderAsync(m, null, "P");
        var q = await database.InsertFolderAsync(m, null, "Q");
        var f3 = await InsertEntryAsync(kind, m, q.Id, "doc", ContentRepositoryTestData.PublicId(3), createdAt);
        var f2 = await InsertEntryAsync(kind, n, null, "DOC", ContentRepositoryTestData.PublicId(2), createdAt);
        var f1 = await InsertEntryAsync(kind, m, p.Id, "Doc", ContentRepositoryTestData.PublicId(1), createdAt);
        await using var scope = database.CreateScope();
        var mounts = new[] { m, n };
        var type = kind == EntryKind.File ? ContentEntryTypeFilter.File : ContentEntryTypeFilter.Folder;

        foreach (var descending in new[] { false, true })
        {
            var expected = descending ? new[] { f3.Id, f2.Id, f1.Id } : new[] { f1.Id, f2.Id, f3.Id };
            var nameCriteria = ContentRepositoryTestData.Criteria(
                text: "doc", type: type, sort: ContentSearchSort.Name, descending: descending);
            var pages = await CollectSearchAsync(scope, mounts, nameCriteria, 1);
            Assert.That(ContentRepositoryAssertions.Ids(pages), Is.EqualTo(expected),
                $"kind={kind} sort=NAME descending={descending}");
            Assert.That(pages[^1].NextCursor, Is.Null);

            if (kind == EntryKind.Folder)
            {
                var sizeCriteria = ContentRepositoryTestData.Criteria(
                    text: "doc", type: type, sort: ContentSearchSort.Size, descending: descending);
                var sizePages = await CollectSearchAsync(scope, mounts, sizeCriteria, 1);
                Assert.That(ContentRepositoryAssertions.Ids(sizePages), Is.EqualTo(expected),
                    $"kind={kind} sort=SIZE descending={descending}");
                Assert.That(sizePages[^1].NextCursor, Is.Null);
            }
        }
    }

    [Test]
    public async Task ReadAsync_RP_47_DB_12_ShouldContinueByNamePositionAcrossMountsAndChanges()
    {
        var m = database!.MountId;
        var n = database.OtherMountId;
        var mountH = await ContentRepositoryTestData.InsertMountAsync(database, FolderRepositoryTestDatabase.SpaceId, "Mount H");
        await database.InsertFileAsync(m, null, "ADoc");
        var eDoc = await database.InsertFileAsync(m, null, "EDoc");
        var bDoc = await database.InsertFileAsync(n, null, "BDoc");
        await database.InsertFileAsync(n, null, "DDoc");
        await database.InsertFileAsync(mountH, null, "ABDoc");
        var cDoc = await database.InsertFileAsync(mountH, null, "CDoc");
        await using var scope = database.CreateScope();
        var criteria = ContentRepositoryTestData.Criteria(
            text: "doc", sort: ContentSearchSort.Name, descending: false);

        var first = FolderRepositoryAssertions.RequireSuccess(
            await SearchAsync(scope, new[] { m, n }, criteria, null, 2));
        Assert.Multiple(() =>
        {
            Assert.That(first.Items.Select(item => item.Name), Is.EqualTo(new[] { "ADoc", "BDoc" }));
            Assert.That(first.NextCursor, Is.Not.Null);
        });

        var changedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(2);
        await using (var competitor = await database.OpenConnectionAsync())
        await using (var transaction = await competitor.BeginTransactionAsync())
        {
            await competitor.ExecuteAsync(
                "DELETE FROM directory_entries WHERE id = @Id", new { Id = bDoc.Id }, transaction);
            await competitor.ExecuteAsync(
                "UPDATE directory_entries SET name = 'FDoc', normalized_name = 'FDOC' WHERE id = @Id",
                new { Id = eDoc.Id }, transaction);
            await competitor.ExecuteAsync("""
                WITH entry AS (
                    INSERT INTO directory_entries
                        (public_id, space_id, mount_id, parent_folder_id, entry_type, name, normalized_name,
                         lifecycle_status, created_by_user_id, version, created_at, updated_at)
                    VALUES (gen_random_uuid(), (SELECT space_id FROM mounts WHERE id = @MountId), @MountId, NULL,
                            'FILE', 'BBDoc', 'BBDOC', 'ACTIVE', @UserId, 1, @ChangedAt, @ChangedAt)
                    RETURNING id, mount_id
                )
                INSERT INTO files (id, mount_id, storage_provider, storage_object_key, size_bytes, mime_type, scan_status)
                SELECT id, mount_id, 'local', 'files/' || id::text, 1, 'application/octet-stream', 'PENDING'
                FROM entry;
                """, new
            {
                MountId = m,
                UserId = FolderRepositoryTestDatabase.UserId,
                ChangedAt = changedAt,
            }, transaction);
            await transaction.CommitAsync();
        }

        var second = FolderRepositoryAssertions.RequireSuccess(
            await SearchAsync(scope, new[] { m, mountH }, criteria, first.NextCursor, 2));

        Assert.Multiple(() =>
        {
            Assert.That(second.Items.Select(item => item.Id), Is.EqualTo(new[] { cDoc.Id, eDoc.Id }));
            Assert.That(second.Items.Select(item => item.Name), Is.EqualTo(new[] { "CDoc", "FDoc" }));
            Assert.That(second.NextCursor, Is.Null);
            Assert.That(second.Items.Select(item => item.Name), Has.No.Member("BBDoc"));
            Assert.That(second.Items.Select(item => item.Name), Has.No.Member("ABDoc"));
        });
    }

    [Test]
    public async Task ReadAsync_RP_47_DB_13_WithMalformedOrMismatchedCursors_ShouldReturnCursorInvalid()
    {
        var m = database!.MountId;
        var createdAt = FolderRepositoryTestDatabase.CreatedAt;
        await database.InsertFileAsync(m, null, "Doc", updatedAt: createdAt.AddMinutes(1));
        await database.InsertFileAsync(m, null, "Doc2", updatedAt: createdAt.AddMinutes(2));
        await using var scope = database.CreateScope();
        var mounts = new[] { m };

        var relevanceCriteria = ContentRepositoryTestData.Criteria(
            text: "doc", sort: ContentSearchSort.Relevance, descending: false);
        var updatedAtCriteria = ContentRepositoryTestData.Criteria(
            text: "doc", sort: ContentSearchSort.UpdatedAt, descending: true);
        var relevance = FolderRepositoryAssertions.RequireSuccess(
            await SearchAsync(scope, mounts, relevanceCriteria, null, 1));
        var updatedAt = FolderRepositoryAssertions.RequireSuccess(
            await SearchAsync(scope, mounts, updatedAtCriteria, null, 1));
        var relevanceToken = relevance.NextCursor!;
        var updatedAtToken = updatedAt.NextCursor!;
        Assert.Multiple(() =>
        {
            Assert.That(relevanceToken, Is.Not.Null);
            Assert.That(updatedAtToken, Is.Not.Null);
        });

        var malformed = new (string Context, string Cursor)[]
        {
            ("unparseable", "not-a-cursor"),
            ("unsupported version", ContentCursorMutator.SetVersion(relevanceToken, 999)),
            ("match stage 0", ContentCursorMutator.SetGroup(relevanceToken, JsonValue.Create(0))),
            ("match stage 4", ContentCursorMutator.SetGroup(relevanceToken, JsonValue.Create(4))),
            ("missing sort kind", ContentCursorMutator.Remove(relevanceToken, CursorField.SortKind)),
            ("missing match stage", ContentCursorMutator.Remove(relevanceToken, CursorField.Group)),
            ("missing updated-at", ContentCursorMutator.Remove(relevanceToken, CursorField.SortValue)),
            ("missing public id", ContentCursorMutator.Remove(relevanceToken, CursorField.PublicId)),
        };

        foreach (var (context, cursor) in malformed)
        {
            var result = await SearchAsync(scope, mounts, relevanceCriteria, cursor, 1);
            ContentRepositoryAssertions.AssertCursorInvalid(result, context);
        }

        ContentRepositoryAssertions.AssertCursorInvalid(
            await SearchAsync(scope, mounts, updatedAtCriteria, relevanceToken, 1), "relevance token for updated-at");
        ContentRepositoryAssertions.AssertCursorInvalid(
            await SearchAsync(scope, mounts, relevanceCriteria, updatedAtToken, 1), "updated-at token for relevance");
    }

    [Test]
    public async Task ReadAsync_RP_47_DB_14_ShouldReadTheCommittedTagSnapshotWithoutTracking()
    {
        var m = database!.MountId;
        var tags = new TagRepositoryTestData(database);
        var space = FolderRepositoryTestDatabase.SpaceId;
        var u = await tags.InsertTagAsync(space, "U");
        var f = await database.InsertFileAsync(m, null, "F");
        var link = await tags.InsertFileTagAsync(space, m, f.Id, u.Id);
        var changedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        await using var holder = await database.OpenConnectionAsync();
        await using var holderTransaction = await holder.BeginTransactionAsync();
        await holder.ExecuteAsync(
            "UPDATE file_tags SET deleted_at = @ChangedAt WHERE id = @Id",
            new { Id = link.Id, ChangedAt = changedAt }, holderTransaction);
        await using var scope = database.CreateScope();
        var criteria = ContentRepositoryTestData.Criteria(tagPublicIds: new[] { u.PublicId });

        var first = FolderRepositoryAssertions.RequireSuccess(
            await SearchAsync(scope, new[] { m }, criteria, null, 50).WaitAsync(FolderRepositoryTestDatabase.Timeout));
        Assert.Multiple(() =>
        {
            Assert.That(first.Items.Select(item => item.Id), Is.EqualTo(new[] { f.Id }));
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });

        await holderTransaction.CommitAsync();

        var second = FolderRepositoryAssertions.RequireSuccess(
            await SearchAsync(scope, new[] { m }, criteria, null, 50));
        Assert.Multiple(() =>
        {
            ContentRepositoryAssertions.AssertEmpty(second);
            Assert.That(first.Items.Select(item => item.Id), Is.EqualTo(new[] { f.Id }));
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ReadAsync_RP_47_DB_15_WhileTableIsExclusivelyLocked_ShouldCancelOrReturnDependencyUnavailable(bool cancel)
    {
        var m = database!.MountId;
        await database.InsertFileAsync(m, null, "Doc");
        await using var tableLock = await ContentRepositoryLocking.HoldTableLockAsync(database);
        await using var scope = database.CreateScope();
        using var cancellation = new CancellationTokenSource();
        var reader = await ContentRepositoryLocking.StartReaderAsync(
            scope,
            ct => SearchAsync(scope, new[] { m }, ContentRepositoryTestData.Criteria(text: "doc"), null, 50, ct),
            cancellation.Token);
        await using var observer = await database.OpenConnectionAsync();

        await ContentRepositoryLocking.WaitUntilBlockedByAsync(observer, reader, tableLock.BackendPid);

        if (cancel)
        {
            await cancellation.CancelAsync();
            Assert.ThrowsAsync<OperationCanceledException>(async () => await reader.Call);
        }
        else
        {
            await ContentRepositoryLocking.TerminateSessionAsync(observer, reader.BackendPid);
            var result = await reader.Call;
            FolderRepositoryAssertions.AssertErrorCode(result, ErrorCodes.Common.DependencyUnavailable);
        }
    }

    [Test]
    public async Task ReadAsync_RP_47_DB_16_WithUnknownScanStatusLabel_ShouldPropagateConversionFailure()
    {
        await using var unknown = await ContentUnknownScanDatabase.CreateAsync(database!);
        await using (var sql = await unknown.OpenConnectionAsync())
        {
            await sql.ExecuteAsync("""
                WITH entry AS (
                    INSERT INTO directory_entries
                        (public_id, space_id, mount_id, parent_folder_id, entry_type, name, normalized_name,
                         lifecycle_status, created_by_user_id, version, created_at, updated_at)
                    VALUES (gen_random_uuid(), @SpaceId, @MountId, NULL, 'FILE', 'Doc', 'DOC', 'ACTIVE', 1, 1, @Now, @Now)
                    RETURNING id
                )
                INSERT INTO files (id, mount_id, storage_provider, storage_object_key, size_bytes, mime_type, scan_status)
                SELECT id, @MountId, 'local', 'files/unknown-doc', 1, 'application/octet-stream',
                       'UNMAPPED_SCAN'::file_scan_status_t
                FROM entry;
                """, new
            {
                SpaceId = unknown.SpaceId,
                MountId = unknown.MountId,
                Now = FolderRepositoryTestDatabase.CreatedAt,
            });
        }

        await using var scope = unknown.CreateScope();
        var exception = Assert.ThrowsAsync<InvalidOperationException>(
            async () => await scope.ContentSearch.ReadAsync(
                unknown.SpaceId,
                new[] { unknown.MountId },
                ContentRepositoryTestData.Criteria(text: "doc"),
                null,
                50));
        Assert.That(exception, Is.Not.InstanceOf<NotImplementedException>());
    }

    [Test]
    public async Task ReadAsync_RP_47_DB_17_WithCursorFromTheOtherGroup_ShouldResolveItAsPosition()
    {
        var m = database!.MountId;
        var aDoc = await database.InsertFolderAsync(m, null, "ADoc");
        var bDoc = await database.InsertFolderAsync(m, null, "BDoc");
        var cDoc = await database.InsertFileAsync(m, null, "CDoc");
        var dDoc = await database.InsertFileAsync(m, null, "DDoc");
        await using var scope = database.CreateScope();
        var mounts = new[] { m };

        foreach (var descending in new[] { false, true })
        {
            var allCriteria = ContentRepositoryTestData.Criteria(
                text: "doc", type: ContentEntryTypeFilter.All, sort: ContentSearchSort.Name, descending: descending);
            var folderPage = FolderRepositoryAssertions.RequireSuccess(
                await SearchAsync(scope, mounts, allCriteria, null, 1));
            var fileCriteria = ContentRepositoryTestData.Criteria(
                text: "doc", type: ContentEntryTypeFilter.File, sort: ContentSearchSort.Name, descending: descending);
            var filePage = FolderRepositoryAssertions.RequireSuccess(
                await SearchAsync(scope, mounts, fileCriteria, null, 1));
            Assert.Multiple(() =>
            {
                Assert.That(folderPage.NextCursor, Is.Not.Null);
                Assert.That(filePage.NextCursor, Is.Not.Null);
            });

            var fileFromFolderCursor = await SearchAsync(scope, mounts, fileCriteria, folderPage.NextCursor, 50);
            var folderFromFileCursor = await SearchAsync(scope, mounts, allCriteria with { Type = ContentEntryTypeFilter.Folder }, filePage.NextCursor, 50);
            Assert.That(fileFromFolderCursor.IsSuccess, Is.True, fileFromFolderCursor.ToString());
            Assert.That(folderFromFileCursor.IsSuccess, Is.True, folderFromFileCursor.ToString());

            var expectedFiles = descending ? new[] { dDoc.Id, cDoc.Id } : new[] { cDoc.Id, dDoc.Id };
            Assert.Multiple(() =>
            {
                Assert.That(fileFromFolderCursor.Value.Items.Select(item => item.Id), Is.EqualTo(expectedFiles));
                Assert.That(fileFromFolderCursor.Value.NextCursor, Is.Null);
                Assert.That(folderFromFileCursor.Value.Items, Is.Empty);
                Assert.That(folderFromFileCursor.Value.NextCursor, Is.Null);
                Assert.That(folderFromFileCursor.Value.Items.Select(item => item.Id), Has.No.Member(aDoc.Id));
                Assert.That(folderFromFileCursor.Value.Items.Select(item => item.Id), Has.No.Member(bDoc.Id));
            });
        }
    }

    private static readonly object?[] WildcardCases =
    {
        new object?[] { "A%B", "A%B" },
        new object?[] { "A_B", "A_B" },
        new object?[] { "A!B", "A!B" },
        new object?[] { "A!%B", "A!%B" },
        new object?[] { "A\\%B", null },
        new object?[] { "A\\_B", null },
        new object?[] { "A\\", null },
    };

    private async Task<long> SeedWildcardNamesAsync()
    {
        var m = database!.MountId;
        foreach (var name in new[] { "A%B", "A_B", "A!B", "A!%B", "AXB", "AB", "A%" })
        {
            await database.InsertFileAsync(m, null, name);
        }

        return m;
    }

    private async Task<ContentRepositoryTestData.SixEntryScenario> SeedSplitSixEntriesAsync()
    {
        var t = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        var parentM = await database!.InsertFolderAsync(database.MountId, null, "Holder M");
        var parentN = await database.InsertFolderAsync(database.OtherMountId, null, "Holder N");
        var d2 = await database.InsertFolderAsync(
            database.OtherMountId, parentN.Id, "ZuluDoc", publicId: ContentRepositoryTestData.PublicId(1), updatedAt: t);
        var f2 = await database.InsertFileAsync(
            database.OtherMountId, parentN.Id, "BirdDoc", sizeBytes: 9,
            publicId: ContentRepositoryTestData.PublicId(5), updatedAt: t.Microsecond(1));
        var f4 = await database.InsertFileAsync(
            database.OtherMountId, parentN.Id, "DoveDoc", sizeBytes: 4294967296,
            publicId: ContentRepositoryTestData.PublicId(3), updatedAt: t);
        var d1 = await database.InsertFolderAsync(
            database.MountId, parentM.Id, "alphaDoc", publicId: ContentRepositoryTestData.PublicId(2), updatedAt: t);
        var f1 = await database.InsertFileAsync(
            database.MountId, parentM.Id, "ableDoc", sizeBytes: 0,
            publicId: ContentRepositoryTestData.PublicId(6), updatedAt: t);
        var f3 = await database.InsertFileAsync(
            database.MountId, parentM.Id, "cedarDoc", sizeBytes: 9,
            publicId: ContentRepositoryTestData.PublicId(4), updatedAt: t.Microsecond(-1));
        return new ContentRepositoryTestData.SixEntryScenario(d1, d2, f1, f2, f3, f4);
    }

    private Task<SeededEntry> InsertEntryAsync(
        EntryKind kind,
        long mountId,
        long? parentFolderId,
        string name,
        Guid publicId,
        DateTimeOffset updatedAt) =>
        kind == EntryKind.File
            ? database!.InsertFileAsync(mountId, parentFolderId, name, publicId: publicId, updatedAt: updatedAt)
            : database!.InsertFolderAsync(mountId, parentFolderId, name, publicId: publicId, updatedAt: updatedAt);

    private static ContentSearchSort ToSearchSort(ContentChildrenSort sort) => sort switch
    {
        ContentChildrenSort.Name => ContentSearchSort.Name,
        ContentChildrenSort.Size => ContentSearchSort.Size,
        _ => ContentSearchSort.UpdatedAt,
    };

    private Task<Result<ContentEntryReadPage>> SearchAsync(
        FolderRepositoryScope scope,
        IReadOnlyCollection<long> mountIds,
        ContentSearchReadCriteria criteria,
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default) =>
        scope.ContentSearch.ReadAsync(
            FolderRepositoryTestDatabase.SpaceId, mountIds, criteria, cursor, limit, cancellationToken);

    private Task<IReadOnlyList<ContentEntryReadPage>> CollectSearchAsync(
        FolderRepositoryScope scope,
        IReadOnlyCollection<long> mountIds,
        ContentSearchReadCriteria criteria,
        int limit) =>
        ContentRepositoryAssertions.CollectPagesAsync(
            cursor => SearchAsync(scope, mountIds, criteria, cursor, limit));

    private static void AssertPageSizes(IReadOnlyList<ContentEntryReadPage> pages, int limit)
    {
        for (var index = 0; index < pages.Count; index++)
        {
            var isLast = index == pages.Count - 1;
            if (isLast)
            {
                Assert.That(pages[index].Items.Count, Is.InRange(1, limit), $"page {index} size");
            }
            else
            {
                Assert.That(pages[index].Items.Count, Is.EqualTo(limit), $"page {index} size");
            }

            Assert.That(pages[index].NextCursor is null, Is.EqualTo(isLast), $"page {index} cursor");
        }
    }

    public enum EntryKind
    {
        File,
        Folder,
    }
}
