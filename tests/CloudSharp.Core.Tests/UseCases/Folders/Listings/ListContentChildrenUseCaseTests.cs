using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.UseCases.Files.Dtos;
using CloudSharp.Core.UseCases.Folders.Dtos;
using CloudSharp.Core.UseCases.Folders.Listings;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Folders.Listings;

[TestFixture]
public sealed class ListContentChildrenUseCaseTests
{
    [Test]
    public async Task ExecuteAsync_ShouldReturnRootPageWithDefaultListingOptions()
    {
        // Arrange
        var mount = ReadContext(SpaceStatus.Archived, MountStatus.Archived);
        var folder = new FolderChildDto(PublicId(1), null, "Documents", ContentLifecycleStatus.Trashing, Now);
        var file = new FileChildDto(
            PublicId(2), null, "report.pdf", ContentLifecycleStatus.Active, Now, 2048, "application/pdf",
            FileScanStatus.Passed, FileAccessStatus.Available, FilePreviewStatus.Available, []);
        var folderReader = new RecordingFolderReader();
        var childrenReader = new RecordingChildrenReader(new ContentChildrenPageDto([folder, file], "next-position"));

        // Act
        var result = await new ListContentChildrenUseCase(folderReader, childrenReader)
            .ExecuteAsync(new ListContentChildrenQuery(mount));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.Items, Is.EqualTo(new ContentChildDto[] { folder, file }));
        Assert.That(result.Value.NextCursor, Is.EqualTo("next-position"));
        Assert.That(folderReader.Reads, Is.Empty);
        Assert.That(childrenReader.Reads.Single(), Is.EqualTo(new ChildrenRead(
            mount.MountId, null, null, 50, ContentChildrenType.All, ContentChildrenSort.UpdatedAt, true)));
    }

    [TestCase(ContentChildrenType.Folder, ContentChildrenSort.Name, false, 1)]
    [TestCase(ContentChildrenType.File, ContentChildrenSort.Size, true, 100)]
    public async Task ExecuteAsync_ShouldReadPageAtResolvedFolderWithRequestedOptions(
        ContentChildrenType type, ContentChildrenSort sort, bool descending, int limit)
    {
        // Arrange
        var mount = ReadContext();
        var parent = Snapshot(10);
        var folderReader = new RecordingFolderReader(parent);
        var childrenReader = new RecordingChildrenReader(new ContentChildrenPageDto([], null));
        var query = new ListContentChildrenQuery(
            mount, parent.Folder.PublicId, "position", limit, type, sort, descending);

        // Act
        var result = await new ListContentChildrenUseCase(folderReader, childrenReader).ExecuteAsync(query);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.Items, Is.Empty);
        Assert.That(result.Value.NextCursor, Is.Null);
        Assert.That(folderReader.Reads.Single(), Is.EqualTo((mount.MountId, parent.Folder.PublicId)));
        Assert.That(childrenReader.Reads.Single(), Is.EqualTo(new ChildrenRead(
            mount.MountId, parent.Folder.Id, query.Cursor, limit, type, sort, descending)));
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
        var childrenReader = new RecordingChildrenReader(new ContentChildrenPageDto([], null));
        var useCase = new ListContentChildrenUseCase(new RecordingFolderReader(parent), childrenReader);
        var query = new ListContentChildrenQuery(ReadContext(), parent.Folder.PublicId);

        // Act
        var result = await useCase.ExecuteAsync(query);

        // Assert
        AssertError(result, expectedErrorCode);
        Assert.That(childrenReader.Reads, Is.Empty);
    }

    [Test]
    public async Task ExecuteAsync_ShouldReturnResourceNotFoundForFolderOutsideMount()
    {
        // Arrange
        var mount = ReadContext();
        var parent = Snapshot(10, mountId: mount.MountId + 1);
        var childrenReader = new RecordingChildrenReader(new ContentChildrenPageDto([], null));
        var useCase = new ListContentChildrenUseCase(new RecordingFolderReader(parent), childrenReader);

        // Act
        var result = await useCase.ExecuteAsync(new ListContentChildrenQuery(mount, parent.Folder.PublicId));

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(childrenReader.Reads, Is.Empty);
    }

    [Test]
    public async Task ExecuteAsync_ShouldPropagatePageReaderFailure()
    {
        // Arrange
        var folderReader = new RecordingFolderReader();
        var failure = CommonError.DependencyUnavailable();
        var childrenReader = new RecordingChildrenReader(new ContentChildrenPageDto([], null)) { Failure = failure };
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
        var childrenReader = new RecordingChildrenReader(new ContentChildrenPageDto([], null));
        var useCase = new ListContentChildrenUseCase(folderReader, childrenReader);

        // Act
        var result = await useCase.ExecuteAsync(query);

        // Assert
        AssertValidationError(result, expectedCode, property);
        Assert.That(folderReader.Reads, Is.Empty);
        Assert.That(childrenReader.Reads, Is.Empty);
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
        yield return new TestCaseData(query with { Type = (ContentChildrenType)0 }, ErrorCodes.Content.ListTypeInvalid,
            nameof(query.Type)).SetName("{m}(unknown type)");
        yield return new TestCaseData(query with { Sort = (ContentChildrenSort)0 }, ErrorCodes.Content.ListSortInvalid,
            nameof(query.Sort)).SetName("{m}(unknown sort)");
    }

    private sealed record ChildrenRead(
        long MountId, long? ParentFolderId, string? Cursor, int Limit, ContentChildrenType Type,
        ContentChildrenSort Sort, bool Descending);

    private sealed class RecordingChildrenReader(ContentChildrenPageDto page) : IContentChildrenReader
    {
        public List<ChildrenRead> Reads { get; } = [];
        public IError? Failure { get; init; }

        public Task<Result<ContentChildrenPageDto>> ReadAsync(
            long mountId, long? parentFolderId, string? cursor, int limit, ContentChildrenType type,
            ContentChildrenSort sort, bool descending, CancellationToken cancellationToken = default)
        {
            Reads.Add(new ChildrenRead(mountId, parentFolderId, cursor, limit, type, sort, descending));
            return Task.FromResult(Failure is { } failure ? Result.Fail<ContentChildrenPageDto>(failure) : Result.Ok(page));
        }
    }
}
