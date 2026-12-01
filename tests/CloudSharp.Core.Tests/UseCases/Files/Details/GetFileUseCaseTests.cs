using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Core.Tests.UseCases.Folders;
using CloudSharp.Core.UseCases.Files.Details;
using CloudSharp.Core.UseCases.Files.Dtos;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Files.FileTestData;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Files.Details;

[TestFixture]
public sealed class GetFileUseCaseTests
{
    private const string Summary = "Quarterly report";

    [TestCase(ContentLifecycleStatus.Active, false, FilePreviewStatus.Pending)]
    [TestCase(ContentLifecycleStatus.Active, true, FilePreviewStatus.Pending)]
    [TestCase(ContentLifecycleStatus.Trashing, true, FilePreviewStatus.Blocked)]
    [TestCase(ContentLifecycleStatus.Trashed, true, FilePreviewStatus.Blocked)]
    public async Task ExecuteAsync_ShouldReturnStoredDetailsAndVersion(
        ContentLifecycleStatus status,
        bool hasTrashingParent,
        FilePreviewStatus previewStatus)
    {
        // Arrange
        var mount = ReadContext(SpaceStatus.Archived, MountStatus.Archived);
        var parent = hasTrashingParent ? Snapshot(21, status: ContentLifecycleStatus.Trashing) : null;
        var stored = StoredFile(parent: parent, status: status, checksum: hasTrashingParent ? Checksum : null);
        var file = stored.File;
        var reader = new RecordingFileReader(stored);
        var ancestry = new RecordingFolderAncestryReader();
        if (parent is not null)
        {
            ancestry.SeedChain([parent]);
        }

        var annotations = new RecordingFileAnnotationReader();
        var scanPolicy = new RecordingMalwareScanPolicyReader();

        // Act
        var result = await UseCase(reader, annotations, scanPolicy, ancestry).ExecuteAsync(new GetFileQuery(mount, file.PublicId));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        var detail = result.Value.File;
        Assert.That(result.Value.Version, Is.EqualTo(file.Version));
        Assert.That(detail.FilePublicId, Is.EqualTo(file.PublicId));
        Assert.That(detail.SpacePublicId, Is.EqualTo(mount.Space.SpacePublicId));
        Assert.That(detail.MountPublicId, Is.EqualTo(mount.MountPublicId));
        Assert.That(detail.ParentFolderPublicId, Is.EqualTo(stored.ParentFolderPublicId));
        Assert.That(detail.Ancestors, Is.EqualTo(Ancestors(parent is null ? [] : [parent])));
        Assert.That(detail.Name, Is.EqualTo(file.Name));
        Assert.That(detail.SizeBytes, Is.EqualTo(file.SizeBytes));
        Assert.That(detail.MimeType, Is.EqualTo(file.MimeType));
        Assert.That(detail.Sha256Checksum, Is.EqualTo(file.Sha256Checksum));
        Assert.That(detail.LifecycleStatus, Is.EqualTo(status));
        Assert.That(detail.Scan, Is.EqualTo(new FileScanDto(FileScanStatus.Pending)));
        Assert.That(detail.AccessStatus, Is.EqualTo(FileAccessStatus.Available));
        Assert.That(detail.Preview, Is.EqualTo(new FilePreviewDto(previewStatus, null, false)));
        Assert.That(detail.AiMetadata, Is.Null);
        Assert.That(detail.Tags, Is.Empty);
        Assert.That(detail.CreatedAt, Is.EqualTo(file.CreatedAt));
        Assert.That(detail.UpdatedAt, Is.EqualTo(file.UpdatedAt));
        Assert.That(reader.Reads.Single(), Is.EqualTo((mount.MountId, file.PublicId)));
    }

    [Test]
    public async Task ExecuteAsync_ShouldReturnAncestorsFromTopLevelToParent()
    {
        // Arrange
        var mount = ReadContext();
        var chain = Chain(2);
        var stored = StoredFile(parent: chain[^1]);
        var reader = new RecordingFileReader(stored);
        var ancestry = new RecordingFolderAncestryReader();
        ancestry.SeedChain(chain);

        // Act
        var result = await UseCase(
                reader, new RecordingFileAnnotationReader(), new RecordingMalwareScanPolicyReader(), ancestry)
            .ExecuteAsync(new GetFileQuery(mount, stored.File.PublicId));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.File.Ancestors, Is.EqualTo(Ancestors(chain)));
        Assert.That(ancestry.Reads.Single(), Is.EqualTo((mount.MountId, chain[^1].Folder.Id)));
    }

    [Test]
    public async Task ExecuteAsync_ShouldPropagateAncestryReadFailure()
    {
        // Arrange
        var failure = CommonError.DependencyUnavailable();
        var stored = StoredFile(parent: Snapshot(21));
        var reader = new RecordingFileReader(stored);
        var ancestry = new RecordingFolderAncestryReader { Failure = failure };

        // Act
        var result = await UseCase(
                reader, new RecordingFileAnnotationReader(), new RecordingMalwareScanPolicyReader(), ancestry)
            .ExecuteAsync(new GetFileQuery(ReadContext(), stored.File.PublicId));

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors.Single(), Is.SameAs(failure));
    }

    [TestCase(ContentLifecycleStatus.Purging)]
    [TestCase(ContentLifecycleStatus.Purged)]
    public async Task ExecuteAsync_ShouldMaskFileInPurgeLifecycle(ContentLifecycleStatus status)
    {
        // Arrange
        var stored = StoredFile(status: status);
        var reader = new RecordingFileReader(stored);
        var annotations = new RecordingFileAnnotationReader();
        var scanPolicy = new RecordingMalwareScanPolicyReader();

        // Act
        var result = await UseCase(reader, annotations, scanPolicy).ExecuteAsync(
            new GetFileQuery(ReadContext(), stored.File.PublicId));

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(annotations.Reads, Is.Empty);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ExecuteAsync_ShouldMaskUnresolvedFile(bool pointsToFileInAnotherMount)
    {
        // Arrange
        var mount = ReadContext();
        var otherFile = StoredFile(mountId: mount.MountId + 1);
        var reader = new RecordingFileReader(otherFile);
        var annotations = new RecordingFileAnnotationReader();
        var scanPolicy = new RecordingMalwareScanPolicyReader();
        var publicId = pointsToFileInAnotherMount ? otherFile.File.PublicId : Snapshot(21).Folder.PublicId;

        // Act
        var result = await UseCase(reader, annotations, scanPolicy).ExecuteAsync(new GetFileQuery(mount, publicId));

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(reader.Reads.Single(), Is.EqualTo((mount.MountId, publicId)));
        Assert.That(annotations.Reads, Is.Empty);
    }

    [TestCaseSource(nameof(PreviewCases))]
    public async Task ExecuteAsync_ShouldReturnPreview(FileAnnotationSnapshot annotation, FilePreviewDto expectedPreview)
    {
        // Arrange
        var stored = StoredFile();
        var reader = new RecordingFileReader(stored);
        var annotations = new RecordingFileAnnotationReader();
        annotations.Seed(stored.File.Id, annotation);
        var scanPolicy = new RecordingMalwareScanPolicyReader();

        // Act
        var result = await UseCase(reader, annotations, scanPolicy).ExecuteAsync(
            new GetFileQuery(ReadContext(), stored.File.PublicId));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.File.Preview, Is.EqualTo(expectedPreview));
        Assert.That(annotations.Reads.Single(), Is.EqualTo(new[] { stored.File.Id }));
    }

    [TestCase(MalwareResponseLevel.Restrict, FileAccessStatus.Restricted)]
    [TestCase(MalwareResponseLevel.Quarantine, FileAccessStatus.Quarantined)]
    public async Task ExecuteAsync_ShouldBlockPreviewAndHideSummary(
        MalwareResponseLevel level,
        FileAccessStatus expectedAccessStatus)
    {
        // Arrange
        var stored = StoredFile(scanStatus: FileScanStatus.Malicious);
        var reader = new RecordingFileReader(stored);
        var annotations = new RecordingFileAnnotationReader();
        annotations.Seed(stored.File.Id, AnalyzedPdf());
        var scanPolicy = new RecordingMalwareScanPolicyReader(new MalwareScanPolicy(true, level));

        // Act
        var result = await UseCase(reader, annotations, scanPolicy).ExecuteAsync(
            new GetFileQuery(ReadContext(), stored.File.PublicId));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.File.Scan, Is.EqualTo(new FileScanDto(FileScanStatus.Malicious)));
        Assert.That(result.Value.File.AccessStatus, Is.EqualTo(expectedAccessStatus));
        Assert.That(result.Value.File.Preview, Is.EqualTo(new FilePreviewDto(FilePreviewStatus.Blocked, null, false)));
        Assert.That(result.Value.File.AiMetadata, Is.Null);
    }

    [Test]
    public async Task ExecuteAsync_ShouldBlockPreviewAndKeepSummary()
    {
        // Arrange
        var stored = StoredFile(status: ContentLifecycleStatus.Trashed, scanStatus: FileScanStatus.Passed);
        var reader = new RecordingFileReader(stored);
        var annotations = new RecordingFileAnnotationReader();
        annotations.Seed(stored.File.Id, AnalyzedPdf());
        var scanPolicy = new RecordingMalwareScanPolicyReader(new MalwareScanPolicy(true, MalwareResponseLevel.Quarantine));

        // Act
        var result = await UseCase(reader, annotations, scanPolicy).ExecuteAsync(
            new GetFileQuery(ReadContext(), stored.File.PublicId));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.File.AccessStatus, Is.EqualTo(FileAccessStatus.Available));
        Assert.That(result.Value.File.Preview, Is.EqualTo(new FilePreviewDto(FilePreviewStatus.Blocked, null, false)));
        Assert.That(result.Value.File.AiMetadata, Is.EqualTo(new FileAiMetadataDto(FileAnalysisStatus.Completed, 1, Summary)));
    }

    [TestCaseSource(nameof(UnrestrictedMalwareCases))]
    public async Task ExecuteAsync_ShouldKeepPreviewAndSummary(
        MalwareScanPolicy policy,
        DateTimeOffset? releasedAt,
        FileAccessStatus expectedAccessStatus)
    {
        // Arrange
        var stored = StoredFile(scanStatus: FileScanStatus.Malicious, malwareReleasedAt: releasedAt);
        var reader = new RecordingFileReader(stored);
        var annotations = new RecordingFileAnnotationReader();
        annotations.Seed(stored.File.Id, AnalyzedPdf());
        var scanPolicy = new RecordingMalwareScanPolicyReader(policy);

        // Act
        var result = await UseCase(reader, annotations, scanPolicy).ExecuteAsync(
            new GetFileQuery(ReadContext(), stored.File.PublicId));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.File.Scan, Is.EqualTo(new FileScanDto(FileScanStatus.Malicious)));
        Assert.That(result.Value.File.AccessStatus, Is.EqualTo(expectedAccessStatus));
        Assert.That(result.Value.File.Preview, Is.EqualTo(new FilePreviewDto(FilePreviewStatus.Available, "PDF", true)));
        Assert.That(result.Value.File.AiMetadata, Is.EqualTo(new FileAiMetadataDto(FileAnalysisStatus.Completed, 1, Summary)));
    }

    [Test]
    public async Task ExecuteAsync_ShouldReturnAppliedSummaryAndPreferredTags()
    {
        // Arrange
        const string color = "#0066AA";
        var stored = StoredFile();
        var reader = new RecordingFileReader(stored);
        var annotations = new RecordingFileAnnotationReader();
        var scanPolicy = new RecordingMalwareScanPolicyReader();
        var alpha = new FileTagReadSnapshot(PublicId(101), "alpha", "ALPHA", color, FileTagSource.Manual, null);
        var zeta = new FileTagReadSnapshot(PublicId(102), "Zeta", "ZETA", color, FileTagSource.Manual, null);
        var beta = new FileTagReadSnapshot(PublicId(103), "beta", "BETA", color, FileTagSource.Auto, 0.85m);
        var gamma = new FileTagReadSnapshot(PublicId(104), "Gamma", "GAMMA", color, FileTagSource.Auto, 0.75m);
        annotations.Seed(stored.File.Id, new FileAnnotationSnapshot(
            null, null, false, new FileAiMetadataReadSnapshot(FileAnalysisStatus.Processing, 2, Summary),
            [
                gamma, beta with { Confidence = 0.50m }, zeta,
                alpha with { Source = FileTagSource.Auto, Confidence = 0.95m }, beta, alpha,
            ]));

        // Act
        var result = await UseCase(reader, annotations, scanPolicy).ExecuteAsync(
            new GetFileQuery(ReadContext(), stored.File.PublicId));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.File.AiMetadata, Is.EqualTo(
            new FileAiMetadataDto(FileAnalysisStatus.Processing, 2, Summary)));
        Assert.That(result.Value.File.Tags, Is.EqualTo(new[]
        {
            new FileTagDto(alpha.TagPublicId, "alpha", color, FileTagSource.Manual, null),
            new FileTagDto(zeta.TagPublicId, "Zeta", color, FileTagSource.Manual, null),
            new FileTagDto(beta.TagPublicId, "beta", color, FileTagSource.Auto, 0.85m),
            new FileTagDto(gamma.TagPublicId, "Gamma", color, FileTagSource.Auto, 0.75m),
        }));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ExecuteAsync_ShouldPropagateReadFailure(bool annotationsFail)
    {
        // Arrange
        var stored = StoredFile();
        var failure = CommonError.DependencyUnavailable();
        var reader = new RecordingFileReader(stored) { Failure = annotationsFail ? null : failure };
        var annotations = new RecordingFileAnnotationReader { Failure = annotationsFail ? failure : null };
        var scanPolicy = new RecordingMalwareScanPolicyReader();

        // Act
        var result = await UseCase(reader, annotations, scanPolicy).ExecuteAsync(
            new GetFileQuery(ReadContext(), stored.File.PublicId));

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors.Single(), Is.SameAs(failure));
        Assert.That(annotations.Reads, Has.Count.EqualTo(annotationsFail ? 1 : 0));
    }

    [Test]
    public async Task ExecuteAsync_ShouldPropagateScanPolicyFailure()
    {
        // Arrange
        var stored = StoredFile();
        var failure = CommonError.DependencyUnavailable();
        var reader = new RecordingFileReader(stored);
        var annotations = new RecordingFileAnnotationReader();
        var scanPolicy = new RecordingMalwareScanPolicyReader { Failure = failure };

        // Act
        var result = await UseCase(reader, annotations, scanPolicy).ExecuteAsync(
            new GetFileQuery(ReadContext(), stored.File.PublicId));

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors.Single(), Is.SameAs(failure));
        Assert.That(scanPolicy.ReadCount, Is.EqualTo(1));
    }

    [TestCaseSource(nameof(InvalidQueries))]
    public async Task ExecuteAsync_ShouldReturnValidationErrorBeforeReading(
        GetFileQuery query,
        string code,
        string property)
    {
        // Arrange
        var reader = new RecordingFileReader();
        var annotations = new RecordingFileAnnotationReader();
        var scanPolicy = new RecordingMalwareScanPolicyReader();

        // Act
        var result = await UseCase(reader, annotations, scanPolicy).ExecuteAsync(query);

        // Assert
        AssertValidationError(result, code, property);
        Assert.That(reader.Reads, Is.Empty);
        Assert.That(annotations.Reads, Is.Empty);
        Assert.That(scanPolicy.ReadCount, Is.Zero);
    }

    private static GetFileUseCase UseCase(
        RecordingFileReader reader,
        RecordingFileAnnotationReader annotations,
        RecordingMalwareScanPolicyReader scanPolicy,
        RecordingFolderAncestryReader? ancestry = null) =>
        new(reader, ancestry ?? new RecordingFolderAncestryReader(), annotations, scanPolicy);

    private static FileAnnotationSnapshot AnalyzedPdf() => new(
        FileAnalysisStatus.Completed, new FileMetadataReadSnapshot("PDF"), true,
        new FileAiMetadataReadSnapshot(FileAnalysisStatus.Completed, 1, Summary), []);

    private static IEnumerable<TestCaseData> PreviewCases()
    {
        yield return new TestCaseData(
            new FileAnnotationSnapshot(FileAnalysisStatus.Processing, null, false, null, []),
            new FilePreviewDto(FilePreviewStatus.Pending, null, false)).SetName("{m}(metadata is processing)");
        yield return new TestCaseData(
            new FileAnnotationSnapshot(FileAnalysisStatus.Failed, null, false, null, []),
            new FilePreviewDto(FilePreviewStatus.Failed, null, false)).SetName("{m}(metadata failed without an applied result)");
        yield return new TestCaseData(
            new FileAnnotationSnapshot(FileAnalysisStatus.Completed, new FileMetadataReadSnapshot(null), false, null, []),
            new FilePreviewDto(FilePreviewStatus.Unsupported, null, false)).SetName("{m}(applied metadata has no preview kind)");
        yield return new TestCaseData(
            new FileAnnotationSnapshot(FileAnalysisStatus.Failed, new FileMetadataReadSnapshot("PDF"), true, null, []),
            new FilePreviewDto(FilePreviewStatus.Available, "PDF", true)).SetName("{m}(applied result survives failed reanalysis)");
    }

    private static IEnumerable<TestCaseData> UnrestrictedMalwareCases()
    {
        yield return new TestCaseData(
                new MalwareScanPolicy(true, MalwareResponseLevel.Warn), null, FileAccessStatus.Warning)
            .SetName("{m}(warn level)");
        yield return new TestCaseData(
                new MalwareScanPolicy(false, MalwareResponseLevel.Quarantine), null, FileAccessStatus.Available)
            .SetName("{m}(scanning is off)");
        yield return new TestCaseData(
                new MalwareScanPolicy(true, MalwareResponseLevel.Quarantine), (DateTimeOffset?)Now.AddDays(-2),
                FileAccessStatus.Available)
            .SetName("{m}(released by system admin)");
    }

    private static IEnumerable<TestCaseData> InvalidQueries()
    {
        var query = new GetFileQuery(ReadContext(), PublicId(801));
        yield return new TestCaseData(query with { Mount = null! }, ErrorCodes.Mount.AuthorizationContextRequired,
            nameof(GetFileQuery.Mount)).SetName("{m}(missing Mount context)");
        yield return new TestCaseData(query with { FilePublicId = Guid.Empty }, ErrorCodes.Content.InvalidReference,
            nameof(GetFileQuery.FilePublicId)).SetName("{m}(empty file PublicId)");
        yield return new TestCaseData(
            query with { FilePublicId = Guid.Parse("00000000-0000-7000-0000-000000000801") },
            ErrorCodes.Content.InvalidReference, nameof(GetFileQuery.FilePublicId)).SetName("{m}(file PublicId with wrong UUID variant)");
    }
}
