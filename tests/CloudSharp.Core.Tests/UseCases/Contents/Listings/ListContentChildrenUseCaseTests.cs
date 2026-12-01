using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Core.Tests.UseCases.Files;
using CloudSharp.Core.Tests.UseCases.Folders;
using CloudSharp.Core.UseCases.Contents;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Core.UseCases.Contents.Listings;
using CloudSharp.Core.UseCases.Files.Dtos;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Files.FileTestData;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Contents.Listings;

[TestFixture]
public sealed class ListContentChildrenUseCaseTests
{
    [Test]
    public async Task ExecuteAsync_ShouldReturnRootPageWithDefaultListingOptions()
    {
        // Arrange
        var mount = ReadContext(SpaceStatus.Archived, MountStatus.Archived);
        var folder = new FolderEntryReadSnapshot(
            101, mount.MountId, PublicId(101), null, "Documents", ContentLifecycleStatus.Trashing, Now);
        var folderReader = new RecordingFolderReader();
        var childrenReader = new RecordingChildrenReader(folder) { NextCursor = "next-position" };
        var useCase = new ListContentChildrenUseCase(folderReader, childrenReader);

        // Act
        var result = await useCase.ExecuteAsync(new ListContentChildrenQuery(mount));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.Items.Single(), Is.EqualTo(
            new FolderEntryDto(folder.PublicId, null, folder.Name, ContentLifecycleStatus.Trashing, folder.UpdatedAt)));
        Assert.That(result.Value.NextCursor, Is.EqualTo("next-position"));
        Assert.That(folderReader.Reads, Is.Empty);
        Assert.That(childrenReader.Reads.Single(), Is.EqualTo(new ChildrenRead(
            mount.Space.SpaceId, mount.MountId, null, null, 50, ContentEntryTypeFilter.All, ContentChildrenSort.UpdatedAt, true)));
    }

    [TestCase(ContentEntryTypeFilter.Folder, ContentChildrenSort.Name, false, 1)]
    [TestCase(ContentEntryTypeFilter.File, ContentChildrenSort.Size, true, 100)]
    public async Task ExecuteAsync_ShouldReadPageAtResolvedFolderWithRequestedOptions(
        ContentEntryTypeFilter type, ContentChildrenSort sort, bool descending, int limit)
    {
        // Arrange
        var mount = ReadContext();
        var ancestor = Snapshot(9, status: ContentLifecycleStatus.Trashing);
        var parent = Snapshot(10, parent: ancestor);
        var folderReader = new RecordingFolderReader(ancestor, parent);
        var childrenReader = new RecordingChildrenReader();
        var useCase = new ListContentChildrenUseCase(folderReader, childrenReader);
        var query = new ListContentChildrenQuery(
            mount, parent.Folder.PublicId, "position", limit, type, sort, descending);

        // Act
        var result = await useCase.ExecuteAsync(query);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.Items, Is.Empty);
        Assert.That(result.Value.NextCursor, Is.Null);
        Assert.That(folderReader.Reads.Single(), Is.EqualTo((mount.MountId, parent.Folder.PublicId)));
        Assert.That(childrenReader.Reads.Single(), Is.EqualTo(new ChildrenRead(
            mount.Space.SpaceId, mount.MountId, parent.Folder.Id, query.Cursor, limit, type, sort, descending)));
    }

    [TestCase(true, MalwareResponseLevel.Warn, FileAccessStatus.Warning, FilePreviewStatus.Available)]
    [TestCase(true, MalwareResponseLevel.Restrict, FileAccessStatus.Restricted, FilePreviewStatus.Blocked)]
    [TestCase(false, MalwareResponseLevel.Restrict, FileAccessStatus.Available, FilePreviewStatus.Available)]
    public async Task ExecuteAsync_ShouldProjectFilesUsingPageAnnotationsAndScanPolicy(
        bool scanEnabled,
        MalwareResponseLevel responseLevel,
        FileAccessStatus expectedAccessStatus,
        FilePreviewStatus expectedPreviewStatus)
    {
        // Arrange
        var mount = ReadContext();
        var parent = Snapshot(10);
        var parentPublicId = parent.Folder.PublicId;
        var folder = new FolderEntryReadSnapshot(
            101, mount.MountId, PublicId(101), parentPublicId, "Reports", ContentLifecycleStatus.Active, Now);
        var detected = new FileEntryReadSnapshot(
            801, mount.MountId, PublicId(801), parentPublicId, "Report.pdf", ContentLifecycleStatus.Active, Now,
            2048, "application/pdf", FileScanStatus.Malicious, MalwareReleasedAt: null);
        var releasedAt = Now.AddHours(-1);
        var released = detected with
        {
            Id = 802,
            PublicId = PublicId(802),
            Name = "Released.pdf",
            UpdatedAt = releasedAt,
            MalwareReleasedAt = releasedAt,
        };
        var folderReader = new RecordingFolderReader(parent);
        var childrenReader = new RecordingChildrenReader(folder, detected, released);
        var annotationReader = new RecordingFileAnnotationReader();
        var tag = new FileTagReadSnapshot(PublicId(901), "Reports", "REPORTS", "#123456", FileTagSource.Auto, 0.9m);
        annotationReader.Seed(detected.Id, new FileAnnotationSnapshot(
            FileAnalysisStatus.Processing, new FileMetadataReadSnapshot("PDF"), false, null,
            [tag, tag with { Source = FileTagSource.Manual, Confidence = null }]));
        var scanPolicyReader = new RecordingMalwareScanPolicyReader(new MalwareScanPolicy(scanEnabled, responseLevel));
        var useCase = new ListContentChildrenUseCase(folderReader, childrenReader, annotationReader, scanPolicyReader);

        // Act
        var result = await useCase.ExecuteAsync(new ListContentChildrenQuery(mount, parentPublicId));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.Items.Select(item => item.PublicId),
            Is.EqualTo(new[] { folder.PublicId, detected.PublicId, released.PublicId }));
        Assert.That(result.Value.Items[0], Is.EqualTo(new FolderEntryDto(
            folder.PublicId, parentPublicId, folder.Name, folder.LifecycleStatus, folder.UpdatedAt)));

        var files = result.Value.Items.OfType<FileEntryDto>().ToArray();
        Assert.That(files, Has.Length.EqualTo(2));
        Assert.That(files[0].ParentFolderPublicId, Is.EqualTo(parentPublicId));
        Assert.That(files[0].Name, Is.EqualTo(detected.Name));
        Assert.That(files[0].LifecycleStatus, Is.EqualTo(detected.LifecycleStatus));
        Assert.That(files[0].UpdatedAt, Is.EqualTo(detected.UpdatedAt));
        Assert.That(files[0].SizeBytes, Is.EqualTo(detected.SizeBytes));
        Assert.That(files[0].MimeType, Is.EqualTo(detected.MimeType));
        Assert.That(files[0].ScanStatus, Is.EqualTo(FileScanStatus.Malicious));
        Assert.That(files[0].AccessStatus, Is.EqualTo(expectedAccessStatus));
        Assert.That(files[0].PreviewStatus, Is.EqualTo(expectedPreviewStatus));
        Assert.That(files[0].Tags.Single(), Is.EqualTo(
            new FileTagDto(tag.TagPublicId, tag.Name, tag.Color, FileTagSource.Manual, null)));

        Assert.That(files[1].ScanStatus, Is.EqualTo(FileScanStatus.Malicious));
        Assert.That(files[1].AccessStatus, Is.EqualTo(FileAccessStatus.Available));
        Assert.That(files[1].PreviewStatus, Is.EqualTo(FilePreviewStatus.Pending));
        Assert.That(files[1].Tags, Is.Empty);
        Assert.That(annotationReader.Reads.Single(), Is.EquivalentTo(new[] { detected.Id, released.Id }));
        Assert.That(scanPolicyReader.ReadCount, Is.EqualTo(1));
    }

    [TestCase(false, TestName = "{m}(file annotations)")]
    [TestCase(true, TestName = "{m}(scan policy)")]
    public async Task ExecuteAsync_ShouldPropagateFileProjectionReaderFailure(bool failScanPolicy)
    {
        // Arrange
        var mount = ReadContext();
        var failure = CommonError.DependencyUnavailable();
        var file = new FileEntryReadSnapshot(
            801, mount.MountId, PublicId(801), null, "Report.pdf", ContentLifecycleStatus.Active, Now,
            2048, "application/pdf", FileScanStatus.Passed, MalwareReleasedAt: null);
        var folderReader = new RecordingFolderReader();
        var childrenReader = new RecordingChildrenReader(file);
        var annotationReader = new RecordingFileAnnotationReader { Failure = failScanPolicy ? null : failure };
        var scanPolicyReader = new RecordingMalwareScanPolicyReader { Failure = failScanPolicy ? failure : null };
        var useCase = new ListContentChildrenUseCase(folderReader, childrenReader, annotationReader, scanPolicyReader);

        // Act
        var result = await useCase.ExecuteAsync(new ListContentChildrenQuery(mount));

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors.Single(), Is.SameAs(failure));
    }

    [TestCase(ContentLifecycleStatus.Trashing, ErrorCodes.Folder.InvalidStatus)]
    [TestCase(ContentLifecycleStatus.Trashed, ErrorCodes.Folder.InvalidStatus)]
    [TestCase(ContentLifecycleStatus.Purging, ErrorCodes.Common.ResourceNotFound)]
    [TestCase(ContentLifecycleStatus.Purged, ErrorCodes.Common.ResourceNotFound)]
    public async Task ExecuteAsync_ShouldRejectUnavailableParent(
        ContentLifecycleStatus status, string expectedErrorCode)
    {
        // Arrange
        var parent = Snapshot(10, status: status);
        var childrenReader = new RecordingChildrenReader();
        var useCase = new ListContentChildrenUseCase(new RecordingFolderReader(parent), childrenReader);
        var query = new ListContentChildrenQuery(ReadContext(), parent.Folder.PublicId, Cursor: "next-position");

        // Act
        var result = await useCase.ExecuteAsync(query);

        // Assert
        AssertError(result, expectedErrorCode);
        Assert.That(childrenReader.Reads, Is.Empty);
    }

    [TestCase(1, 0)]
    [TestCase(0, 1)]
    public async Task ExecuteAsync_ShouldReturnResourceNotFoundForFolderOutsideScope(
        int mountIdOffset, int spaceIdOffset)
    {
        // Arrange
        var mount = ReadContext();
        var parent = Snapshot(10, mountId: mount.MountId + mountIdOffset, spaceId: mount.Space.SpaceId + spaceIdOffset);
        var childrenReader = new RecordingChildrenReader();
        var useCase = new ListContentChildrenUseCase(new RecordingFolderReader(parent), childrenReader);

        // Act
        var result = await useCase.ExecuteAsync(new ListContentChildrenQuery(mount, parent.Folder.PublicId));

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(childrenReader.Reads, Is.Empty);
    }

    [Test]
    public async Task ExecuteAsync_ShouldReturnResourceNotFoundForFilePublicId()
    {
        // Arrange
        var storedFile = StoredFile();
        var folderReader = new RecordingFolderReader();
        var childrenReader = new RecordingChildrenReader();
        var useCase = new ListContentChildrenUseCase(folderReader, childrenReader);
        var query = new ListContentChildrenQuery(ReadContext(), storedFile.File.PublicId);

        // Act
        var result = await useCase.ExecuteAsync(query);

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(folderReader.Reads.Single(), Is.EqualTo((query.Mount.MountId, storedFile.File.PublicId)));
        Assert.That(childrenReader.Reads, Is.Empty);
    }

    [Test]
    public async Task ExecuteAsync_ShouldPropagateParentReaderFailure()
    {
        // Arrange
        var failure = CommonError.DependencyUnavailable();
        var folderReader = new RecordingFolderReader { Failure = failure };
        var childrenReader = new RecordingChildrenReader();
        var useCase = new ListContentChildrenUseCase(folderReader, childrenReader);
        var query = new ListContentChildrenQuery(ReadContext(), PublicId(10));

        // Act
        var result = await useCase.ExecuteAsync(query);

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors.Single(), Is.SameAs(failure));
        Assert.That(childrenReader.Reads, Is.Empty);
    }

    [Test]
    public async Task ExecuteAsync_ShouldPropagatePageReaderFailure()
    {
        // Arrange
        var folderReader = new RecordingFolderReader();
        var failure = CommonError.DependencyUnavailable();
        var childrenReader = new RecordingChildrenReader { Failure = failure };
        var useCase = new ListContentChildrenUseCase(folderReader, childrenReader);

        // Act
        var result = await useCase.ExecuteAsync(new ListContentChildrenQuery(ReadContext()));

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors.Single(), Is.SameAs(failure));
    }

    [Test]
    public async Task ExecuteAsync_ShouldReturnDependencyUnavailableWithoutDependencies()
    {
        // Arrange
        var useCase = new ListContentChildrenUseCase();
        var query = new ListContentChildrenQuery(ReadContext());

        // Act
        var result = await useCase.ExecuteAsync(query);

        // Assert
        AssertError(result, ErrorCodes.Common.DependencyUnavailable);
    }

    [TestCaseSource(nameof(InvalidQueries))]
    public async Task ExecuteAsync_ShouldReturnValidationErrorWithoutReading(
        ListContentChildrenQuery query, string expectedCode, string property)
    {
        // Arrange
        var folderReader = new RecordingFolderReader();
        var childrenReader = new RecordingChildrenReader();
        var annotationReader = new RecordingFileAnnotationReader();
        var scanPolicyReader = new RecordingMalwareScanPolicyReader();
        var useCase = new ListContentChildrenUseCase(folderReader, childrenReader, annotationReader, scanPolicyReader);

        // Act
        var result = await useCase.ExecuteAsync(query);

        // Assert
        AssertValidationError(result, expectedCode, property);
        Assert.That(folderReader.Reads, Is.Empty);
        Assert.That(childrenReader.Reads, Is.Empty);
        Assert.That(annotationReader.Reads, Is.Empty);
        Assert.That(scanPolicyReader.ReadCount, Is.Zero);
    }

    private static IEnumerable<TestCaseData> InvalidQueries()
    {
        var query = new ListContentChildrenQuery(ReadContext());
        yield return new TestCaseData(query with { Mount = null! }, ErrorCodes.Mount.AuthorizationContextRequired,
            nameof(query.Mount)).SetName("{m}(missing Mount context)");
        yield return new TestCaseData(query with { FolderPublicId = Guid.Empty }, ErrorCodes.Content.InvalidReference,
            nameof(query.FolderPublicId)).SetName("{m}(invalid folder PublicId)");
        yield return new TestCaseData(query with { Cursor = " " }, ErrorCodes.Common.CursorInvalid,
            nameof(query.Cursor)).SetName("{m}(blank position)");
        yield return new TestCaseData(query with { Limit = 0 }, ErrorCodes.Content.ListLimitInvalid,
            nameof(query.Limit)).SetName("{m}(zero limit)");
        yield return new TestCaseData(query with { Limit = 101 }, ErrorCodes.Content.ListLimitInvalid,
            nameof(query.Limit)).SetName("{m}(limit exceeds 100)");
        yield return new TestCaseData(query with { Type = (ContentEntryTypeFilter)0 }, ErrorCodes.Content.ListTypeInvalid,
            nameof(query.Type)).SetName("{m}(unknown type)");
        yield return new TestCaseData(query with { Sort = (ContentChildrenSort)0 }, ErrorCodes.Content.ListSortInvalid,
            nameof(query.Sort)).SetName("{m}(unknown sort)");
    }

    private sealed record ChildrenRead(
        long SpaceId, long MountId, long? ParentFolderId, string? Cursor, int Limit, ContentEntryTypeFilter Type,
        ContentChildrenSort Sort, bool Descending);

    private sealed class RecordingChildrenReader(params ContentEntryReadSnapshot[] items) : IContentChildrenReader
    {
        public List<ChildrenRead> Reads { get; } = [];
        public string? NextCursor { get; init; }
        public IError? Failure { get; init; }

        public Task<Result<ContentEntryReadPage>> ReadAsync(
            long spaceId, long mountId, long? parentFolderId, string? cursor, int limit, ContentEntryTypeFilter type,
            ContentChildrenSort sort, bool descending, CancellationToken cancellationToken = default)
        {
            Reads.Add(new ChildrenRead(spaceId, mountId, parentFolderId, cursor, limit, type, sort, descending));
            return Task.FromResult(Failure is { } failure
                ? Result.Fail<ContentEntryReadPage>(failure)
                : Result.Ok(new ContentEntryReadPage(items, NextCursor)));
        }
    }
}
