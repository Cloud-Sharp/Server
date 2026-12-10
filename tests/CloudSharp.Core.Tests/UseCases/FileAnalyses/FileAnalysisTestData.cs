using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Common.Actors;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Core.Domain.Users;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.FileAnalyses;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using ContentFile = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Tests.UseCases.FileAnalyses;

internal static class FileAnalysisTestData
{
    public const string ProviderFailed = "ANALYSIS_PROVIDER_FAILED";
    public const string Timeout = "ANALYSIS_TIMEOUT";
    public const string Unsupported = "ANALYSIS_UNSUPPORTED";
    public const string TargetUnavailable = "ANALYSIS_TARGET_UNAVAILABLE";
    public const string ScanIncomplete = "ANALYSIS_SCAN_INCOMPLETE";
    public const string StorageMissing = "FILE_STORAGE_MISSING";

    public static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    public static readonly Guid JobId = PublicId(800_001);

    public static ContentFile File(
        long id = 101,
        ContentLifecycleStatus status = ContentLifecycleStatus.Active,
        FileScanStatus scanStatus = FileScanStatus.Pending,
        long version = 4,
        long sizeBytes = 2_048,
        DateTimeOffset? createdAt = null,
        string name = "Report.pdf",
        string? mimeType = "application/pdf",
        long spaceId = SpaceId,
        long mountId = 71)
    {
        var created = createdAt ?? Now.AddDays(-1);
        // 도메인처럼 휴지통 시각은 TRASHED 이후 상태에만, 영구 삭제 시각은 PURGED에만 두고,
        // 수정 시각은 가장 늦은 수명 주기 시각으로 맞춘다.
        DateTimeOffset? trashedAt = status is ContentLifecycleStatus.Trashed or ContentLifecycleStatus.Restoring
            or ContentLifecycleStatus.Purging or ContentLifecycleStatus.Purged
            ? created.AddMinutes(1)
            : null;
        DateTimeOffset? purgedAt = status == ContentLifecycleStatus.Purged ? created.AddMinutes(2) : null;
        var updated = purgedAt ?? trashedAt ?? created;
        return ContentFile.Reconstitute(
            id, PublicId(450_000 + id), spaceId, mountId, null, ActorUserId,
            name, name.ToUpperInvariant(), "test-storage", $"objects/{id}", sizeBytes,
            mimeType, "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
            status, scanStatus, null, status == ContentLifecycleStatus.Active ? null : 900, version, created, updated,
            trashedAt, purgedAt);
    }

    public static FileAnalysis Analysis(
        long id = 501,
        FileAnalysisType type = FileAnalysisType.MalwareScan,
        FileAnalysisStatus status = FileAnalysisStatus.Pending,
        ContentFile? file = null,
        Guid? publicId = null,
        int sequence = 1,
        int? attempt = null,
        Guid? jobId = null,
        DateTimeOffset? createdAt = null,
        DateTimeOffset? startedAt = null,
        string? errorCode = null,
        string? resultJson = null,
        int schemaVersion = 1,
        string? provider = null,
        string? modelVersion = null)
    {
        var created = createdAt ?? Now.AddHours(-1);
        var completed = status is FileAnalysisStatus.Completed or FileAnalysisStatus.Partial or FileAnalysisStatus.Failed
            ? Now.AddMinutes(-1)
            : (DateTimeOffset?)null;
        DateTimeOffset? started = status == FileAnalysisStatus.Pending
            ? null
            : startedAt ?? created.AddMinutes(1);
        var assignedJob = status == FileAnalysisStatus.Pending ? jobId : jobId ?? JobId;
        var effectiveError = errorCode ?? status switch
        {
            FileAnalysisStatus.Partial => ScanIncomplete,
            FileAnalysisStatus.Failed => ProviderFailed,
            _ => null,
        };
        var effectiveResult = status is FileAnalysisStatus.Completed or FileAnalysisStatus.Partial
            ? resultJson ?? ResultJson(type)
            : null;

        return FileAnalysis.Reconstitute(
            id, publicId ?? PublicId(600_000 + id), file?.Id ?? 101, file?.SpaceId ?? SpaceId,
            file?.MountId ?? 71, type, status, schemaVersion, provider ?? $"{type}-provider",
            modelVersion ?? "executor-v1", sequence, assignedJob, effectiveResult, effectiveError,
            attempt ?? (status == FileAnalysisStatus.Pending ? 0 : 1), created, started, completed);
    }

    public static FileAnalysis Copy(FileAnalysis analysis) =>
        FileAnalysis.Reconstitute(
            analysis.Id, analysis.PublicId, analysis.FileId, analysis.SpaceId, analysis.MountId,
            analysis.AnalysisType, analysis.Status, analysis.SchemaVersion, analysis.Provider,
            analysis.ModelVersion, analysis.ExecutionSequence, analysis.JobId, analysis.ResultJson,
            analysis.ErrorCode, analysis.Attempt, analysis.CreatedAt, analysis.StartedAt, analysis.CompletedAt);

    public static ContentFile Copy(ContentFile file) =>
        ContentFile.Reconstitute(
            file.Id, file.PublicId, file.SpaceId, file.MountId, file.ParentFolderId, file.CreatedByUserId,
            file.Name, file.NormalizedName, file.StorageProvider, file.StorageObjectKey, file.SizeBytes,
            file.MimeType, file.Sha256Checksum, file.LifecycleStatus, file.ScanStatus, file.MalwareReleasedAt,
            file.TrashOperationId, file.Version, file.CreatedAt, file.UpdatedAt, file.TrashedAt, file.PurgedAt);

    public static FileAccessReadSnapshot Access(
        ContentFile file,
        SpaceStatus spaceStatus = SpaceStatus.Active,
        MountStatus mountStatus = MountStatus.Active) =>
        new(Copy(file), [], spaceStatus, mountStatus);

    public static AuthorizedMountContext MountContext(
        SpaceStatus spaceStatus = SpaceStatus.Active,
        MountStatus mountStatus = MountStatus.Active,
        long mountId = 71)
    {
        var mount = Mount(mountId, status: mountStatus);
        return global::CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots.MountContext(
            Actor(), mount, spaceStatus: spaceStatus);
    }

    public static AuthorizedAdminContext Admin() => new(CurrentActor.ForSession(
        70, PublicId(40_070), SystemRole.SystemAdmin, PublicId(900_070)));

    public static MalwareScanPolicy ScanPolicy(bool enabled = true) =>
        new(enabled, MalwareResponseLevel.Warn);

    public static Tag AutoTag(long spaceId = SpaceId, string group = "image") =>
        Tag.Reconstitute(
            301, PublicId(700_301), spaceId, null, $"magika:{group}", group, group.ToUpperInvariant(),
            "#112233", TagStatus.Active, 1, Now.AddDays(-2), Now.AddDays(-2), null);

    public static Tag Copy(Tag tag) =>
        Tag.Reconstitute(
            tag.Id, tag.PublicId, tag.SpaceId, tag.CreatedByUserId, tag.AutoTagKey, tag.Name, tag.NormalizedName,
            tag.Color, tag.Status, tag.Version, tag.CreatedAt, tag.UpdatedAt, tag.DeletedAt);

    public static FileAnalysisWorkerSettings Settings(
        int maxAttempts = 3,
        int resultWriteRetryCount = 2,
        int cancellationBatchSize = 100,
        TimeSpan? processingTimeout = null,
        TimeSpan? gracePeriod = null,
        TimeSpan? unplannedLookback = null,
        int maintenanceBatchSize = 100)
    {
        var timeout = processingTimeout ?? TimeSpan.FromMinutes(2);
        var executors = Enum.GetValues<FileAnalysisType>().ToDictionary(
            type => type,
            type => new FileAnalysisExecutorSettings(
                1, $"{type}-current", $"{type}-model-current", maxAttempts, timeout));
        return new FileAnalysisWorkerSettings(
            executors,
            new FileAnalysisRetrySettings(TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5), TimeSpan.Zero),
            new FileAnalysisMaintenanceSettings(
                gracePeriod ?? TimeSpan.FromMinutes(1),
                unplannedLookback ?? TimeSpan.FromHours(24),
                maintenanceBatchSize),
            resultWriteRetryCount,
            cancellationBatchSize);
    }

    public static IError Error(string code) =>
        new FluentResults.Error("The test double returned an error.")
            .WithMetadata(CloudSharpError.ErrorCodeMetadataKey, code);

    public static string ResultJson(FileAnalysisType type) => type switch
    {
        FileAnalysisType.MalwareScan => "{\"verdict\":\"PASSED\"}",
        FileAnalysisType.Metadata => "{\"magikaGroup\":\"image\",\"previewKind\":\"IMAGE\"}",
        FileAnalysisType.Thumbnail => "{\"storageObjectKey\":\"derived/asset\"}",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
    };

    public static IEnumerable<Guid> InvalidPublicIds()
    {
        yield return Guid.Empty;
        yield return Guid.Parse("018f2f5c-78a9-4e31-a4ed-8e7c02f0f6e0");
        yield return Guid.Parse("018f2f5c-78a9-7e31-04ed-8e7c02f0f6e0");
    }

    public static T Success<T>(Result<T> result)
    {
        Assert.That(result.IsSuccess, Is.True);
        return result.Value;
    }

    public static void Failure<T>(Result<T> result, string errorCode, string? propertyName = null)
    {
        Assert.That(result.IsFailed, Is.True);
        var error = result.Errors.Single();
        Assert.That(error.Metadata[CloudSharpError.ErrorCodeMetadataKey], Is.EqualTo(errorCode));
        if (propertyName is not null)
        {
            Assert.That(error.Metadata["PropertyName"], Is.EqualTo(propertyName));
        }
    }

    public static FailedFileAnalysisReadItem FailedItem(
        Guid? analysisPublicId = null,
        FileAnalysisType type = FileAnalysisType.Metadata,
        FileAnalysisStatus status = FileAnalysisStatus.Failed,
        string? errorCode = ProviderFailed,
        int attempt = 3,
        int sequence = 4,
        Guid? filePublicId = null,
        string fileName = "Report.pdf",
        DateTimeOffset? createdAt = null,
        DateTimeOffset? completedAt = null) =>
        new(
            analysisPublicId ?? PublicId(610_001), type, status, errorCode, attempt, sequence,
            filePublicId ?? PublicId(450_101), fileName, createdAt ?? Now.AddHours(-2),
            completedAt ?? Now.AddMinutes(-10));

    public static AdminFailedFileAnalysisReadItem AdminItem(
        FailedFileAnalysisReadItem? analysis = null,
        Guid? spacePublicId = null,
        Guid? mountPublicId = null,
        string? provider = "Metadata-current",
        string? modelVersion = "Metadata-model-current") =>
        new(
            analysis ?? FailedItem(), spacePublicId ?? PublicId(SpaceId),
            mountPublicId ?? PublicId(300_071), provider, modelVersion);

    public static FileAnalysisDto Dto(FailedFileAnalysisReadItem item) =>
        new(item.AnalysisPublicId, item.AnalysisType, item.Status, item.ErrorCode, item.Attempt,
            item.ExecutionSequence, item.FilePublicId, item.FileName, item.CreatedAt, item.CompletedAt);

    public static AdminFileAnalysisDto Dto(AdminFailedFileAnalysisReadItem item) =>
        new(item.Analysis.AnalysisPublicId, item.Analysis.AnalysisType, item.Analysis.Status,
            item.Analysis.ErrorCode, item.Analysis.Attempt, item.Analysis.ExecutionSequence,
            item.Analysis.FilePublicId, item.Analysis.FileName, item.Analysis.CreatedAt,
            item.Analysis.CompletedAt, item.SpacePublicId, item.MountPublicId, item.Provider, item.ModelVersion);
}
