using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Tests.UseCases.Folders;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Core.UseCases.Files.AdminDetails;
using CloudSharp.Core.UseCases.Files.Dtos;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Files.AdminFileTestData;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Files.AdminDetails;

[TestFixture]
public sealed class GetAdminFileUseCaseTests
{
    [TestCase(TestName = "FL-06-DETAIL-NULL ExecuteAsync_ShouldThrowArgumentNullException")]
    public void ExecuteAsync_ShouldThrowArgumentNullException()
    {
        var harness = new AdminFileTestHarness();

        Assert.ThrowsAsync<ArgumentNullException>(async () => await harness.Get.ExecuteAsync(null!));

        harness.AssertNoDependencyCalls();
    }

    [TestCaseSource(nameof(InvalidQueries))]
    public async Task ExecuteAsync_ShouldReturnValidationErrorBeforeReading(
        GetAdminFileQuery query,
        string errorCode,
        string propertyName)
    {
        var harness = new AdminFileTestHarness();

        var result = await harness.Get.ExecuteAsync(query);

        Failure(result, errorCode, propertyName);
        harness.AssertNoDependencyCalls();
    }

    [TestCase(SpaceStatus.Deleting, TestName = "FL-06-09 ExecuteAsync_ShouldReturnFileFromDeletingSpace")]
    [TestCase(SpaceStatus.Deleted, TestName = "FL-06-09 ExecuteAsync_ShouldReturnFileFromDeletedSpace")]
    public async Task ExecuteAsync_ShouldReturnUnscopedDetailWithOrderedAncestors(SpaceStatus spaceStatus)
    {
        var harness = new AdminFileTestHarness();
        var root = Snapshot(1_001, "Root", status: ContentLifecycleStatus.Trashing);
        var parent = Snapshot(1_002, "Parent", parent: root);
        var stored = StoredFile(parent: parent, version: 7,
            spaceId: spaceStatus == SpaceStatus.Deleted ? SpaceId + 1 : SpaceId);
        harness.Seed(stored);
        harness.Ancestry.SeedChain([root, parent]);
        harness.ScanPolicy.Policy = new MalwareScanPolicy(true, MalwareResponseLevel.Quarantine);

        var result = await harness.Get.ExecuteAsync(new GetAdminFileQuery(Admin(), stored.File.PublicId));

        var dto = Success(result);
        var expected = ExpectedDetail(stored, Ancestors([root, parent]), FileAccessStatus.Quarantined,
            new FilePreviewDto(FilePreviewStatus.Blocked, null, false));
        Assert.That(dto, Is.EqualTo(expected));
        Assert.That(harness.Files.FindReads.Single(), Is.EqualTo(stored.File.PublicId));
        Assert.That(harness.Ancestry.Reads.Single(), Is.EqualTo((stored.File.MountId, parent.Folder.Id)));
        Assert.That(harness.Annotations.Reads.Single(), Is.EqualTo(new[] { stored.File.Id }));
        Assert.That(harness.ScanPolicy.ReadCount, Is.EqualTo(1));
        Assert.That(harness.TransactionExecutor.ExecutionCount, Is.Zero);
    }

    [TestCase(TestName = "FL-06-10 ExecuteAsync_ShouldRecalculateAccessAndPreviewFromScanPolicy")]
    public async Task ExecuteAsync_ShouldRecalculateAccessAndPreviewFromScanPolicy()
    {
        var harness = new AdminFileTestHarness();
        var stored = StoredFile(version: 5);
        harness.Seed(stored);
        harness.Annotations.Seed(stored.File.Id, Annotation("IMAGE"));
        var policies = new[]
        {
            new MalwareScanPolicy(true, MalwareResponseLevel.Warn),
            new MalwareScanPolicy(true, MalwareResponseLevel.Restrict),
            new MalwareScanPolicy(true, MalwareResponseLevel.Quarantine),
            new MalwareScanPolicy(false, MalwareResponseLevel.Quarantine),
        };
        var expectedAccess = new[]
        {
            FileAccessStatus.Warning, FileAccessStatus.Restricted,
            FileAccessStatus.Quarantined, FileAccessStatus.Available,
        };
        var expectedPreviews = new[]
        {
            new FilePreviewDto(FilePreviewStatus.Available, "IMAGE", true),
            new FilePreviewDto(FilePreviewStatus.Blocked, null, false),
            new FilePreviewDto(FilePreviewStatus.Blocked, null, false),
            new FilePreviewDto(FilePreviewStatus.Available, "IMAGE", true),
        };
        var results = new List<AdminFileResultDto>();

        foreach (var policy in policies)
        {
            harness.ScanPolicy.Policy = policy;
            var result = await harness.Get.ExecuteAsync(new GetAdminFileQuery(Admin(), stored.File.PublicId));
            results.Add(Success(result));
        }

        Assert.That(results.Select(item => item.File.AccessStatus), Is.EqualTo(expectedAccess));
        Assert.That(results.Select(item => item.File.Preview), Is.EqualTo(expectedPreviews));
        Assert.That(results.Select(item => item.Version), Is.All.EqualTo(5));
        Assert.That(results.Select(item => item.MalwareReleasedAt), Is.All.Null);
        Assert.That(harness.Annotations.Reads, Has.Count.EqualTo(4));
        Assert.That(harness.Annotations.Reads, Is.All.EqualTo(new[] { stored.File.Id }));
        Assert.That(harness.ScanPolicy.ReadCount, Is.EqualTo(4));
    }

    [TestCase(TestName = "FL-06-11 ExecuteAsync_ShouldProjectReleasedRootFileAndSortTags")]
    public async Task ExecuteAsync_ShouldProjectReleasedRootFileAndSortTags()
    {
        var harness = new AdminFileTestHarness();
        var stored = StoredFile(version: 9, checksum: FileTestData.Checksum.ToUpperInvariant(),
            malwareReleasedAt: ReleasedAt);
        var alpha = Tag(701, "alpha", "ALPHA");
        var beta = Tag(702, "beta", "BETA");
        var zeta = Tag(703, "Zeta", "ZETA");
        harness.Seed(stored);
        harness.Annotations.Seed(stored.File.Id, Annotation("PDF", true, zeta, beta, alpha));
        harness.ScanPolicy.Policy = new MalwareScanPolicy(true, MalwareResponseLevel.Quarantine);

        var result = await harness.Get.ExecuteAsync(new GetAdminFileQuery(Admin(), stored.File.PublicId));

        var dto = Success(result);
        var tags = new[]
        {
            new FileTagDto(alpha.TagPublicId, alpha.Name, alpha.Color),
            new FileTagDto(beta.TagPublicId, beta.Name, beta.Color),
            new FileTagDto(zeta.TagPublicId, zeta.Name, zeta.Color),
        };
        var expected = ExpectedDetail(stored, [], FileAccessStatus.Available,
            new FilePreviewDto(FilePreviewStatus.Available, "PDF", true), tags);
        Assert.That(dto, Is.EqualTo(expected));
        Assert.That(dto.File.Sha256Checksum, Is.EqualTo(FileTestData.Checksum));
        Assert.That(harness.Ancestry.Reads, Is.Empty);
        Assert.That(dto.File.Ancestors, Is.Empty);
    }

    [TestCase(TestName = "FL-06-12 ExecuteAsync_ShouldReturnPendingPreviewForMissingAnnotationsAndChecksum")]
    public async Task ExecuteAsync_ShouldReturnPendingPreviewForMissingAnnotationsAndChecksum()
    {
        var harness = new AdminFileTestHarness();
        var stored = StoredFile(scanStatus: FileScanStatus.Passed, checksum: null);
        harness.Seed(stored);

        var result = await harness.Get.ExecuteAsync(new GetAdminFileQuery(Admin(), stored.File.PublicId));

        var dto = Success(result);
        var expected = ExpectedDetail(stored, [], FileAccessStatus.Available,
            new FilePreviewDto(FilePreviewStatus.Pending, null, false));
        Assert.That(dto, Is.EqualTo(expected));
        Assert.That(dto.File.Sha256Checksum, Is.Null);
        Assert.That(dto.File.Tags, Is.Empty);
        Assert.That(harness.Annotations.Reads.Single(), Is.EqualTo(new[] { stored.File.Id }));
    }

    [TestCase(ContentLifecycleStatus.Trashing, TestName = "FL-06-13 ExecuteAsync_ShouldBlockPreviewForTrashingFile")]
    [TestCase(ContentLifecycleStatus.Trashed, TestName = "FL-06-13 ExecuteAsync_ShouldBlockPreviewForTrashedFile")]
    [TestCase(ContentLifecycleStatus.Restoring, TestName = "FL-06-13 ExecuteAsync_ShouldBlockPreviewForRestoringFile")]
    public async Task ExecuteAsync_ShouldKeepLifecycleVisibleAndBlockPreview(ContentLifecycleStatus status)
    {
        var harness = new AdminFileTestHarness();
        var stored = StoredFile(status: status, scanStatus: FileScanStatus.Passed);
        harness.Seed(stored);
        harness.Annotations.Seed(stored.File.Id, Annotation("IMAGE"));

        var result = await harness.Get.ExecuteAsync(new GetAdminFileQuery(Admin(), stored.File.PublicId));

        var dto = Success(result);
        var expected = ExpectedDetail(stored, [], FileAccessStatus.Available,
            new FilePreviewDto(FilePreviewStatus.Blocked, null, false));
        Assert.That(dto, Is.EqualTo(expected));
        Assert.That(dto.File.LifecycleStatus, Is.EqualTo(status));
    }

    [TestCaseSource(nameof(UnavailableFiles))]
    public async Task ExecuteAsync_ShouldReturnNotFoundBeforeProjection(
        AdminFileReadSnapshot? stored,
        Guid filePublicId)
    {
        var harness = new AdminFileTestHarness();
        if (stored is not null)
        {
            harness.Seed(stored);
        }

        var result = await harness.Get.ExecuteAsync(new GetAdminFileQuery(Admin(), filePublicId));

        Failure(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(harness.Files.FindReads.Single(), Is.EqualTo(filePublicId));
        harness.AssertNoDetailProjection();
        Assert.That(harness.TransactionExecutor.ExecutionCount, Is.Zero);
    }

    [TestCase(false, TestName = "FL-06-15 ExecuteAsync_ShouldReturnNotFoundForEmptyAncestry")]
    [TestCase(true, TestName = "FL-06-15 ExecuteAsync_ShouldReturnNotFoundForMismatchedAncestry")]
    public async Task ExecuteAsync_ShouldReturnNotFoundForBrokenAncestry(bool wrongParent)
    {
        var harness = new AdminFileTestHarness();
        var parent = Snapshot(21);
        var stored = StoredFile(parent: parent);
        harness.Seed(stored);
        if (wrongParent)
        {
            harness.Ancestry.Seed(parent.Folder.MountId, parent.Folder.Id,
                [new FolderAncestor(parent.Folder.Id + 1, parent.Folder.PublicId, parent.Folder.Name,
                    parent.Folder.Status)]);
        }

        var result = await harness.Get.ExecuteAsync(new GetAdminFileQuery(Admin(), stored.File.PublicId));

        Failure(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(harness.Ancestry.Reads.Single(), Is.EqualTo((stored.File.MountId, parent.Folder.Id)));
        Assert.That(harness.Annotations.Reads, Is.Empty);
        Assert.That(harness.ScanPolicy.ReadCount, Is.Zero);
    }

    [TestCase("file", TestName = "FL-06-16 ExecuteAsync_ShouldPropagateFileReadFailure")]
    [TestCase("ancestry", TestName = "FL-06-16 ExecuteAsync_ShouldPropagateAncestryReadFailure")]
    [TestCase("annotations", TestName = "FL-06-16 ExecuteAsync_ShouldPropagateAnnotationReadFailure")]
    [TestCase("policy", TestName = "FL-06-16 ExecuteAsync_ShouldPropagateScanPolicyReadFailure")]
    public async Task ExecuteAsync_ShouldPropagateDependencyFailureAndStopReading(string failurePoint)
    {
        var harness = new AdminFileTestHarness();
        var parent = Snapshot(21);
        var stored = StoredFile(parent: parent);
        harness.Seed(stored);
        harness.Ancestry.SeedChain([parent]);
        var failure = Error(ErrorCodes.Common.DependencyUnavailable);
        switch (failurePoint)
        {
            case "file": harness.Files.FindFailure = failure; break;
            case "ancestry": harness.Ancestry.Failure = failure; break;
            case "annotations": harness.Annotations.Failure = failure; break;
            case "policy": harness.ScanPolicy.Failure = failure; break;
        }

        var result = await harness.Get.ExecuteAsync(new GetAdminFileQuery(Admin(), stored.File.PublicId));

        Failure(result, ErrorCodes.Common.DependencyUnavailable);
        Assert.That(result.Errors.Single(), Is.SameAs(failure));
        Assert.That(harness.Files.FindReads, Has.Count.EqualTo(1));
        Assert.That(harness.Ancestry.Reads, Has.Count.EqualTo(failurePoint == "file" ? 0 : 1));
        Assert.That(harness.Annotations.Reads, Has.Count.EqualTo(
            failurePoint is "file" or "ancestry" ? 0 : 1));
        Assert.That(harness.ScanPolicy.ReadCount, Is.EqualTo(failurePoint == "policy" ? 1 : 0));
        Assert.That(harness.TransactionExecutor.ExecutionCount, Is.Zero);
    }

    private static IEnumerable<TestCaseData> InvalidQueries()
    {
        var valid = new GetAdminFileQuery(Admin(), PublicId(450_801));
        yield return new TestCaseData(valid with { Admin = null! },
                ErrorCodes.Admin.AuthorizationContextRequired, nameof(GetAdminFileQuery.Admin))
            .SetName("FL-06-08 ExecuteAsync_ShouldReturnValidationErrorForMissingAdmin");
        var index = 0;
        foreach (var filePublicId in InvalidPublicIds())
        {
            yield return new TestCaseData(valid with { FilePublicId = filePublicId },
                    ErrorCodes.Content.InvalidReference, nameof(GetAdminFileQuery.FilePublicId))
                .SetName($"FL-06-08 ExecuteAsync_ShouldReturnValidationErrorForFilePublicId_{index++}");
        }
    }

    private static IEnumerable<TestCaseData> UnavailableFiles()
    {
        yield return new TestCaseData(null, PublicId(450_999))
            .SetName("FL-06-14 ExecuteAsync_ShouldReturnNotFoundForMissingFile");
        yield return new TestCaseData(null, Snapshot(21).Folder.PublicId)
            .SetName("FL-06-14 ExecuteAsync_ShouldReturnNotFoundForFolderPublicId");
        var purging = StoredFile(802, status: ContentLifecycleStatus.Purging);
        yield return new TestCaseData(purging, purging.File.PublicId)
            .SetName("FL-06-14 ExecuteAsync_ShouldReturnNotFoundForPurgingFile");
        var purged = StoredFile(803, status: ContentLifecycleStatus.Purged);
        yield return new TestCaseData(purged, purged.File.PublicId)
            .SetName("FL-06-14 ExecuteAsync_ShouldReturnNotFoundForPurgedFile");
    }
}
