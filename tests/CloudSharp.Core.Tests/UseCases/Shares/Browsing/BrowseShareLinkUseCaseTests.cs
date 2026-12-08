using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.UseCases.Contents;
using CloudSharp.Core.UseCases.Contents.Listings;
using CloudSharp.Core.UseCases.Shares.Dtos;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Files.FileTestData;
using static CloudSharp.Core.Tests.UseCases.Shares.ShareTestData;
using FolderData = CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Shares.Browsing;

[TestFixture]
public sealed class BrowseShareLinkUseCaseTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task ExecuteAsync_ShouldReturnPositionWithinShareRoot(bool browseRoot)
    {
        // Arrange
        var harness = new PublicShareHarness();
        var outer = FolderData.Snapshot(100, "Internal");
        var root = FolderData.Snapshot(101, "Shared", parent: outer);
        var child = FolderData.Snapshot(102, "Reports", parent: root);
        var link = StoredLink();
        var folder = browseRoot ? root : child;
        var file = StoredFile(parent: folder, scanStatus: FileScanStatus.Malicious).File;
        harness.SeedLink(link, folder: root, ancestors: FolderData.AncestorChain(outer, []));
        harness.Folders.Seed(child);
        harness.Ancestry.SeedChain([outer, root, child]);
        harness.Scan.Policy = new(true, MalwareResponseLevel.Quarantine);
        var entry = new FileEntryReadSnapshot(file.Id, file.MountId, file.PublicId, folder.Folder.PublicId,
            file.Name, file.LifecycleStatus, file.UpdatedAt, file.SizeBytes, file.MimeType, file.ScanStatus, null);
        var children = new ActiveChildrenReader(new([entry], "next-position"));
        var useCase = harness.Browse(children);

        // Act
        var result = await useCase.ExecuteAsync(new(ShareToken, FolderPublicId: browseRoot ? null : folder.Folder.PublicId));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(children.Reads, Is.EqualTo(new[]
        {
            (link.SpaceId, link.MountId, folder.Folder.Id, (string?)null,
                50, ContentEntryTypeFilter.All, ContentChildrenSort.UpdatedAt, true),
        }));
        Assert.That(result.Value.Folder, Is.EqualTo(new PublicShareLocationDto(folder.Folder.PublicId, folder.Folder.Name)));
        var expectedAncestors = browseRoot
            ? Array.Empty<PublicShareLocationDto>()
            : new[] { new PublicShareLocationDto(root.Folder.PublicId, root.Folder.Name) };
        Assert.That(result.Value.Ancestors, Is.EqualTo(expectedAncestors));
        Assert.That(result.Value.NextCursor, Is.EqualTo("next-position"));
        var publicFile = (PublicShareFileEntryDto)result.Value.Items.Single();
        Assert.That(publicFile.PublicId, Is.EqualTo(file.PublicId));
        Assert.That(publicFile.DownloadAvailable, Is.False);
        Assert.That(publicFile.PreviewAvailable, Is.False);
        Assert.That(harness.Touches, Is.EqualTo(new[] { (link.Id, Now) }));
    }

    [Test]
    public async Task ExecuteAsync_ShouldProjectPublicEntriesForRequestedPage()
    {
        // Arrange
        var harness = new PublicShareHarness();
        var root = FolderData.Snapshot(101, "Shared");
        var link = StoredLink(policy: new(AllowPreview: true));
        harness.SeedLink(link, folder: root);
        var subfolder = FolderData.Snapshot(102, "Reports", parent: root).Folder;
        var file = StoredFile(parent: root, scanStatus: FileScanStatus.Passed).File;
        harness.Annotations.Seed(file.Id, new FileAnnotationSnapshot(FileAnalysisStatus.Completed, new("PDF"), false, []));
        var children = new ActiveChildrenReader(new(
        [
            new FolderEntryReadSnapshot(subfolder.Id, subfolder.MountId, subfolder.PublicId, root.Folder.PublicId,
                subfolder.Name, subfolder.Status, subfolder.UpdatedAt),
            new FileEntryReadSnapshot(file.Id, file.MountId, file.PublicId, root.Folder.PublicId, file.Name,
                file.LifecycleStatus, file.UpdatedAt, file.SizeBytes, file.MimeType, file.ScanStatus, null),
        ], null));

        // Act
        var result = await harness.Browse(children).ExecuteAsync(new(
            ShareToken, Cursor: "position-1", Limit: 20, Sort: ContentChildrenSort.Name, Descending: false));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(children.Reads, Is.EqualTo(new[]
        {
            (link.SpaceId, link.MountId, root.Folder.Id, (string?)"position-1",
                20, ContentEntryTypeFilter.All, ContentChildrenSort.Name, false),
        }));
        Assert.That(result.Value.Items, Is.EqualTo(new PublicShareEntryDto[]
        {
            new PublicShareFolderEntryDto(subfolder.PublicId, subfolder.Name, subfolder.UpdatedAt),
            new PublicShareFileEntryDto(file.PublicId, file.Name, file.UpdatedAt, file.SizeBytes, file.MimeType,
                DownloadAvailable: true, PreviewAvailable: true, PreviewKind: "PDF", MalwareWarning: false),
        }));
        Assert.That(result.Value.NextCursor, Is.Null);
        Assert.That(harness.Scan.ReadCount, Is.EqualTo(1));
        Assert.That(harness.Annotations.Reads, Is.EqualTo(new[] { new[] { file.Id } }));
    }

    [Test]
    public async Task ExecuteAsync_ShouldMaskUnknownFolder()
    {
        // Arrange
        var harness = new PublicShareHarness();
        var link = StoredLink();
        harness.SeedLink(link, folder: FolderData.Snapshot(101));
        var unknownFolderPublicId = PublicId(400_999);
        var children = new ActiveChildrenReader(new([], null));

        // Act
        var result = await harness.Browse(children).ExecuteAsync(new(ShareToken, FolderPublicId: unknownFolderPublicId));

        // Assert
        AssertError(result, ErrorCodes.ShareLink.ItemNotFound);
        Assert.That(harness.Folders.Reads, Is.EqualTo(new[] { (link.MountId, unknownFolderPublicId) }));
        Assert.That(children.Reads, Is.Empty);
        Assert.That(harness.Touches, Is.Empty);
    }

    [TestCaseSource(typeof(ShareTestData), nameof(InaccessibleShareRoots))]
    public async Task ExecuteAsync_ShouldMaskInaccessibleShareRoot(
        FolderReadSnapshot root, IReadOnlyList<FolderAncestor> ancestors)
    {
        // Arrange
        var harness = new PublicShareHarness();
        harness.SeedLink(StoredLink(), folder: root, ancestors: ancestors);
        var children = new ActiveChildrenReader(new([], null));

        // Act
        var result = await harness.Browse(children).ExecuteAsync(new(ShareToken));

        // Assert
        AssertError(result, ErrorCodes.ShareLink.NotFound);
        Assert.That(children.Reads, Is.Empty);
        Assert.That(harness.Touches, Is.Empty);
    }

    [TestCase(ContentLifecycleStatus.Active, true)]
    [TestCase(ContentLifecycleStatus.Trashed, false)]
    public async Task ExecuteAsync_ShouldMaskFolderOutsideAccessibleTree(
        ContentLifecycleStatus lifecycleStatus, bool outsideRoot)
    {
        // Arrange
        var harness = new PublicShareHarness();
        var root = FolderData.Snapshot(101);
        var folder = FolderData.Snapshot(102, parent: outsideRoot ? null : root, status: lifecycleStatus);
        harness.SeedLink(StoredLink(), folder: root);
        harness.Folders.Seed(folder);
        harness.Ancestry.SeedChain(outsideRoot ? [folder] : [root, folder]);
        var children = new ActiveChildrenReader(new([], null));

        // Act
        var result = await harness.Browse(children).ExecuteAsync(new(ShareToken, FolderPublicId: folder.Folder.PublicId));

        // Assert
        AssertError(result, ErrorCodes.ShareLink.ItemNotFound);
        Assert.That(children.Reads, Is.Empty);
        Assert.That(harness.Touches, Is.Empty);
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectBrowsingFileLink()
    {
        // Arrange
        var harness = new PublicShareHarness();
        var file = StoredFile().File;
        var link = StoredLink(target: ShareLinkTarget.File(file.SpaceId, file.MountId, file.Id));
        harness.SeedLink(link, file: file);
        var children = new ActiveChildrenReader(new([], null));

        // Act
        var result = await harness.Browse(children).ExecuteAsync(new(ShareToken));

        // Assert
        AssertError(result, ErrorCodes.ShareLink.InvalidTarget);
        Assert.That(children.Reads, Is.Empty);
    }

    [TestCase(null, ErrorCodes.ShareLink.PasswordRequired)]
    [TestCase("wrong password", ErrorCodes.ShareLink.PasswordInvalid)]
    [TestCase(Password, ErrorCodes.ShareLink.InvalidTarget)]
    public async Task ExecuteAsync_ShouldCheckPasswordBeforeTargetType(string? password, string errorCode)
    {
        // Arrange
        var harness = new PublicShareHarness();
        var file = StoredFile(scanStatus: FileScanStatus.Passed).File;
        var link = StoredLink(
            target: ShareLinkTarget.File(file.SpaceId, file.MountId, file.Id),
            passwordHash: harness.Passwords.Hash(Password));
        harness.SeedLink(link, file: file);
        var children = new ActiveChildrenReader(new([], null));

        // Act
        var result = await harness.Browse(children).ExecuteAsync(new(ShareToken, password));

        // Assert
        AssertError(result, errorCode);
        Assert.That(children.Reads, Is.Empty);
        Assert.That(harness.Touches, Is.Empty);
    }

    private sealed class ActiveChildrenReader(ContentEntryReadPage page) : IActiveContentChildrenReader
    {
        public List<(long SpaceId, long MountId, long FolderId, string? Cursor, int Limit,
            ContentEntryTypeFilter Type, ContentChildrenSort Sort, bool Descending)> Reads { get; } = [];

        public Task<Result<ContentEntryReadPage>> ReadActiveAsync(
            long spaceId, long mountId, long parentFolderId, string? cursor, int limit,
            ContentEntryTypeFilter type, ContentChildrenSort sort, bool descending,
            CancellationToken cancellationToken = default)
        {
            Reads.Add((spaceId, mountId, parentFolderId, cursor, limit, type, sort, descending));
            return Task.FromResult(Result.Ok(page));
        }
    }
}
