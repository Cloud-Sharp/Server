using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Memberships;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.Tests.UseCases.Files;
using CloudSharp.Core.UseCases.Contents;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Core.UseCases.Contents.Searches;
using CloudSharp.Core.UseCases.Files.Dtos;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Contents.Searches;

[TestFixture]
public sealed class SearchMountContentUseCaseTests
{
    [Test]
    public async Task ExecuteAsync_ShouldReturnPageFromAuthorizedMount()
    {
        // Arrange
        var mount = ReadContext(SpaceStatus.Archived, MountStatus.Archived);
        var folder = new FolderEntryReadSnapshot(101, mount.MountId, PublicId(101), null,
            "Q3 보고서%_.pdf", ContentLifecycleStatus.Active, Now);
        var readers = new ContentSearchTestReaders(new ContentEntryReadPage([folder], "next-position"));
        var useCase = readers.MountUseCase();
        var query = new SearchMountContentQuery(mount, new("  q3\t 보고서%_.pdf  ", []), "position", Limit: 1);

        // Act
        var result = await useCase.ExecuteAsync(query);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        var hit = result.Value.Items.Single();
        var read = readers.SearchReads.Single();
        Assert.That(hit.MountPublicId, Is.EqualTo(mount.MountPublicId));
        Assert.That(hit.Ancestors, Is.Empty);
        Assert.That(hit.Entry, Is.EqualTo(new FolderEntryDto(
            folder.PublicId, null, folder.Name, folder.LifecycleStatus, folder.UpdatedAt)));
        Assert.That(result.Value.NextCursor, Is.EqualTo("next-position"));
        Assert.That(read.SpaceId, Is.EqualTo(mount.Space.SpaceId));
        Assert.That(read.MountIds, Is.EqualTo(new[] { mount.MountId }));
        Assert.That(read.Cursor, Is.EqualTo("position"));
        Assert.That(read.Limit, Is.EqualTo(1));
        Assert.That(read.Criteria.NormalizedText, Is.EqualTo("Q3\t 보고서%_.PDF"));
        Assert.That(read.Criteria.Terms, Is.EqualTo(new[] { "Q3", "보고서%_.PDF" }));
        Assert.That(read.Criteria.TagPublicIds, Is.Empty);
        Assert.That(read.Criteria.Type, Is.EqualTo(ContentEntryTypeFilter.All));
        Assert.That(read.Criteria.LifecycleStatus, Is.EqualTo(ContentLifecycleStatus.Active));
        Assert.That(read.Criteria.Sort, Is.EqualTo(ContentSearchSort.Relevance));
        readers.AssertNoProjectionReads();
    }

    [Test]
    public async Task ExecuteAsync_ShouldSearchWithDistinctTagsAndDefaultUpdatedAtSort()
    {
        // Arrange
        var mount = ReadContext();
        var tagIds = Enumerable.Range(901, 10).Select(id => PublicId(id)).ToArray();
        var readers = new ContentSearchTestReaders(new ContentEntryReadPage([], null));
        var useCase = readers.MountUseCase();
        var query = new SearchMountContentQuery(mount, new(null, [..tagIds, tagIds[0]]));

        // Act
        var result = await useCase.ExecuteAsync(query);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.Items, Is.Empty);
        Assert.That(result.Value.NextCursor, Is.Null);
        var read = readers.SearchReads.Single();
        Assert.That(read.Cursor, Is.Null);
        Assert.That(read.Limit, Is.EqualTo(50));
        Assert.That(read.Criteria.NormalizedText, Is.Null);
        Assert.That(read.Criteria.Terms, Is.Empty);
        Assert.That(read.Criteria.TagPublicIds, Is.EquivalentTo(tagIds));
        Assert.That(read.Criteria.Sort, Is.EqualTo(ContentSearchSort.UpdatedAt));
        Assert.That(read.Criteria.Descending, Is.True);
        readers.AssertNoProjectionReads();
    }

    [TestCase(ContentSearchSort.Name, false, 1)]
    [TestCase(ContentSearchSort.Size, true, 100)]
    public async Task ExecuteAsync_ShouldForwardExplicitFiltersAndSort(
        ContentSearchSort sort, bool descending, int limit)
    {
        // Arrange
        var mount = ReadContext();
        var readers = new ContentSearchTestReaders(new ContentEntryReadPage([], null));
        var useCase = readers.MountUseCase();
        var criteria = new ContentSearchCriteria("Report", [], ContentEntryTypeFilter.File,
            ContentLifecycleStatus.Trashing, sort, descending);

        // Act
        var result = await useCase.ExecuteAsync(new SearchMountContentQuery(mount, criteria, Limit: limit));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        var read = readers.SearchReads.Single();
        Assert.That(read.Limit, Is.EqualTo(limit));
        Assert.That(read.Criteria.Type, Is.EqualTo(ContentEntryTypeFilter.File));
        Assert.That(read.Criteria.LifecycleStatus, Is.EqualTo(ContentLifecycleStatus.Trashing));
        Assert.That(read.Criteria.Sort, Is.EqualTo(sort));
        Assert.That(read.Criteria.Descending, Is.EqualTo(descending));
    }

    [Test]
    public async Task ExecuteAsync_ShouldProjectMixedHitsUsingPageReaders()
    {
        // Arrange
        var mount = ReadContext();
        var top = Snapshot(110, "Archive", status: ContentLifecycleStatus.Trashing);
        var parent = Snapshot(111, "Q3", parent: top);
        var detected = FileHit(801, "Report.pdf", parent, FileScanStatus.Malicious);
        var childFolder = new FolderEntryReadSnapshot(112, mount.MountId, PublicId(112), parent.Folder.PublicId,
            "Report.pdf drafts", ContentLifecycleStatus.Active, Now) { ParentFolderId = parent.Folder.Id };
        var fileWithoutAnnotations = FileHit(802, "Old Report.pdf", parent);
        var readers = new ContentSearchTestReaders(
            new ContentEntryReadPage([detected, childFolder, fileWithoutAnnotations], null));
        readers.AncestorChains[parent.Folder.Id] = AncestorChain(parent, [top]);
        readers.ScanPolicy.Policy = new MalwareScanPolicy(true, MalwareResponseLevel.Warn);
        var tag = new FileTagReadSnapshot(PublicId(901), "Reports", "REPORTS", "#123456", FileTagSource.Auto, 0.9m);
        readers.Annotations.Seed(detected.Id, new FileAnnotationSnapshot(
            FileAnalysisStatus.Processing, new FileMetadataReadSnapshot("PDF"), false, null,
            [tag, tag with { Source = FileTagSource.Manual, Confidence = null }]));
        var useCase = readers.MountUseCase();

        // Act
        var result = await useCase.ExecuteAsync(new SearchMountContentQuery(mount, new("Report.pdf", [])));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        var hits = result.Value.Items;
        Assert.That(hits.Select(hit => hit.Entry.PublicId),
            Is.EqualTo(new[] { detected.PublicId, childFolder.PublicId, fileWithoutAnnotations.PublicId }));
        Assert.That(hits.Select(hit => hit.MountPublicId), Is.All.EqualTo(mount.MountPublicId));
        var expectedAncestors = Ancestors([top, parent]);
        foreach (var hit in hits)
        {
            Assert.That(hit.Ancestors, Is.EqualTo(expectedAncestors));
        }

        Assert.That(hits[0].Entry, Is.TypeOf<FileEntryDto>());
        var detectedEntry = (FileEntryDto)hits[0].Entry;
        Assert.That(detectedEntry.Name, Is.EqualTo(detected.Name));
        Assert.That(detectedEntry.ParentFolderPublicId, Is.EqualTo(parent.Folder.PublicId));
        Assert.That(detectedEntry.SizeBytes, Is.EqualTo(detected.SizeBytes));
        Assert.That(detectedEntry.MimeType, Is.EqualTo(detected.MimeType));
        Assert.That(detectedEntry.ScanStatus, Is.EqualTo(FileScanStatus.Malicious));
        Assert.That(detectedEntry.AccessStatus, Is.EqualTo(FileAccessStatus.Warning));
        Assert.That(detectedEntry.PreviewStatus, Is.EqualTo(FilePreviewStatus.Available));
        Assert.That(detectedEntry.Tags,
            Is.EqualTo(new[] { new FileTagDto(tag.TagPublicId, tag.Name, tag.Color, FileTagSource.Manual, null) }));
        Assert.That(hits[1].Entry, Is.EqualTo(new FolderEntryDto(
            childFolder.PublicId, parent.Folder.PublicId, childFolder.Name, childFolder.LifecycleStatus, childFolder.UpdatedAt)));

        Assert.That(hits[2].Entry, Is.TypeOf<FileEntryDto>());
        var unannotatedEntry = (FileEntryDto)hits[2].Entry;
        Assert.That(unannotatedEntry.AccessStatus, Is.EqualTo(FileAccessStatus.Available));
        Assert.That(unannotatedEntry.PreviewStatus, Is.EqualTo(FilePreviewStatus.Pending));
        Assert.That(unannotatedEntry.Tags, Is.Empty);
        var ancestryRead = readers.AncestryReads.Single();
        Assert.That(ancestryRead.SpaceId, Is.EqualTo(mount.Space.SpaceId));
        Assert.That(ancestryRead.FolderIds, Is.EqualTo(new[] { parent.Folder.Id }));
        Assert.That(readers.Annotations.Reads.Single(), Is.EquivalentTo(new[] { detected.Id, fileWithoutAnnotations.Id }));
        Assert.That(readers.ScanPolicy.ReadCount, Is.EqualTo(1));
    }

    [TestCase(FailingReader.Search)]
    [TestCase(FailingReader.Ancestry)]
    [TestCase(FailingReader.Annotations)]
    [TestCase(FailingReader.ScanPolicy)]
    public async Task ExecuteAsync_ShouldPropagateReaderFailure(FailingReader failingReader)
    {
        // Arrange
        var mount = ReadContext();
        var parent = Snapshot(110, "Q3");
        var readers = new ContentSearchTestReaders(new ContentEntryReadPage([FileHit(801, "Report.pdf", parent)], null));
        readers.AncestorChains[parent.Folder.Id] = AncestorChain(parent, []);
        var failure = CommonError.DependencyUnavailable();
        switch (failingReader)
        {
            case FailingReader.Search:
                readers.SearchFailure = failure;
                break;
            case FailingReader.Ancestry:
                readers.AncestryFailure = failure;
                break;
            case FailingReader.Annotations:
                readers.Annotations.Failure = failure;
                break;
            case FailingReader.ScanPolicy:
                readers.ScanPolicy.Failure = failure;
                break;
        }

        var useCase = readers.MountUseCase();

        // Act
        var result = await useCase.ExecuteAsync(new SearchMountContentQuery(mount, new("Report", [])));

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors.Single(), Is.SameAs(failure));
        if (failingReader == FailingReader.Search)
        {
            readers.AssertNoProjectionReads();
        }
    }

    [TestCaseSource(typeof(ContentSearchValidationCases), nameof(ContentSearchValidationCases.InvalidQueries))]
    public async Task ExecuteAsync_ShouldRejectInvalidSearchInputBeforeReading(
        ContentSearchCriteria? criteria, string? cursor, int limit, string errorCode, string propertyName)
    {
        // Arrange
        var readers = new ContentSearchTestReaders();
        var useCase = readers.MountUseCase();
        var query = new SearchMountContentQuery(ReadContext(), criteria!, cursor, limit);

        // Act
        var result = await useCase.ExecuteAsync(query);

        // Assert
        AssertValidationError(result, errorCode, propertyName);
        readers.AssertNoReads();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRequireAuthorizedMountBeforeReading()
    {
        // Arrange
        var readers = new ContentSearchTestReaders();
        var useCase = readers.MountUseCase();

        // Act
        var result = await useCase.ExecuteAsync(new SearchMountContentQuery(null!, new("Report", [])));

        // Assert
        AssertValidationError(result, ErrorCodes.Mount.AuthorizationContextRequired, nameof(SearchMountContentQuery.Mount));
        readers.AssertNoReads();
    }

    [Test]
    public async Task ExecuteAsync_ShouldHideMountWithoutFilesRead()
    {
        // Arrange
        var actor = Actor();
        var snapshot = Member(actor, [Role(501, permissions: [SpacePermission.MountView])]);
        var mount = Mount(11);
        var authorizationQuery = new MountAuthorizationQuery(
            actor, snapshot.Space.PublicId, mount.PublicId, [], [SpaceStatus.Active], [MountStatus.Active]);
        var context = MountAuthorizationPolicy.Evaluate(authorizationQuery, snapshot, mount).Value;
        var readers = new ContentSearchTestReaders();
        var useCase = readers.MountUseCase();

        // Act
        var result = await useCase.ExecuteAsync(new SearchMountContentQuery(context, new("report", [])));

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        readers.AssertNoReads();
    }

    private static FileEntryReadSnapshot FileHit(
        long id, string name, FolderReadSnapshot parent, FileScanStatus scanStatus = FileScanStatus.Passed)
    {
        var snapshot = FileTestData.StoredFile(id, parent, name, scanStatus: scanStatus);
        var file = snapshot.File;
        return new FileEntryReadSnapshot(file.Id, file.MountId, file.PublicId, snapshot.ParentFolderPublicId,
            file.Name, file.LifecycleStatus, file.UpdatedAt, file.SizeBytes, file.MimeType, file.ScanStatus, file.MalwareReleasedAt)
        {
            ParentFolderId = file.ParentFolderId,
        };
    }

    public enum FailingReader
    {
        Search,
        Ancestry,
        Annotations,
        ScanPolicy,
    }
}
