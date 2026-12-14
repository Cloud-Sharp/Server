using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Common.Actors;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Users;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.Tests.UseCases.Folders;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Core.UseCases.Files.Dtos;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using ContentFile = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Tests.UseCases.Files;

internal static class AdminFileTestData
{
    public static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset ReleasedAt = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset RenamedAt = new(2026, 12, 1, 11, 0, 0, TimeSpan.Zero);

    public static AuthorizedAdminContext Admin() => new(CurrentActor.ForSession(
        70, PublicId(40_070), SystemRole.SystemAdmin, PublicId(900_070)));

    public static AdminFileReadSnapshot StoredFile(
        long id = 801,
        FolderReadSnapshot? parent = null,
        string name = FileTestData.FileName,
        ContentLifecycleStatus status = ContentLifecycleStatus.Active,
        FileScanStatus scanStatus = FileScanStatus.Malicious,
        long mountId = FolderTestData.MountId,
        long spaceId = SpaceId,
        string? checksum = FileTestData.Checksum,
        DateTimeOffset? malwareReleasedAt = null,
        long version = 7,
        long sizeBytes = 204_800,
        string? mimeType = "application/pdf",
        DateTimeOffset? createdAt = null,
        DateTimeOffset? updatedAt = null)
    {
        var created = createdAt ?? Now.AddDays(-3);
        var trashedAt = status is ContentLifecycleStatus.Trashed or ContentLifecycleStatus.Restoring
            or ContentLifecycleStatus.Purging or ContentLifecycleStatus.Purged
                ? Now.AddDays(-2)
                : (DateTimeOffset?)null;
        var purgedAt = status == ContentLifecycleStatus.Purged ? Now.AddDays(-1) : (DateTimeOffset?)null;
        var updated = updatedAt ?? Now.AddDays(-1);
        foreach (var timestamp in new[] { malwareReleasedAt, trashedAt, purgedAt })
        {
            if (timestamp > updated)
            {
                updated = timestamp.Value;
            }
        }

        var file = ContentFile.Reconstitute(
            id, PublicId(450_000 + id), spaceId, mountId, parent?.Folder.Id, ActorUserId,
            name, name.ToUpperInvariant(), "test-storage", $"objects/{id}", sizeBytes,
            mimeType, checksum, status, scanStatus, malwareReleasedAt,
            status == ContentLifecycleStatus.Active ? null : 900,
            version, created, updated, trashedAt, purgedAt);
        return new AdminFileReadSnapshot(
            file, PublicId(spaceId), PublicId(300_000 + mountId), parent?.Folder.PublicId);
    }

    public static AdminFileReadItem ListItem(
        long id = 801,
        Guid? spacePublicId = null,
        Guid? mountPublicId = null,
        string name = FileTestData.FileName,
        long sizeBytes = 204_800,
        ContentLifecycleStatus lifecycleStatus = ContentLifecycleStatus.Active,
        FileScanStatus scanStatus = FileScanStatus.Malicious,
        DateTimeOffset? malwareReleasedAt = null,
        DateTimeOffset? createdAt = null) =>
        new(
            PublicId(450_000 + id),
            spacePublicId ?? PublicId(SpaceId),
            mountPublicId ?? PublicId(300_000 + FolderTestData.MountId),
            name,
            sizeBytes,
            lifecycleStatus,
            scanStatus,
            malwareReleasedAt,
            createdAt ?? Now.AddDays(-1));

    public static AdminFileListItemDto ListItemDto(AdminFileReadItem item) =>
        new(item.FilePublicId, item.SpacePublicId, item.MountPublicId, item.Name, item.SizeBytes,
            item.LifecycleStatus, item.ScanStatus, item.MalwareReleasedAt, item.CreatedAt);

    public static AdminFileResultDto ExpectedDetail(
        AdminFileReadSnapshot snapshot,
        IReadOnlyList<ContentAncestorDto> ancestors,
        FileAccessStatus accessStatus,
        FilePreviewDto preview,
        IReadOnlyList<FileTagDto>? tags = null)
    {
        var file = snapshot.File;
        return new AdminFileResultDto(
            new FileDto(
                file.PublicId,
                snapshot.SpacePublicId,
                snapshot.MountPublicId,
                snapshot.ParentFolderPublicId,
                ancestors,
                file.Name,
                file.SizeBytes,
                file.MimeType,
                file.Sha256Checksum?.ToLowerInvariant(),
                file.LifecycleStatus,
                new FileScanDto(file.ScanStatus),
                accessStatus,
                preview,
                tags ?? [],
                file.CreatedAt,
                file.UpdatedAt),
            file.MalwareReleasedAt,
            file.Version);
    }

    public static void AssertDetail(AdminFileResultDto actual, AdminFileResultDto expected)
    {
        Assert.Multiple(() =>
        {
            Assert.That(actual.MalwareReleasedAt, Is.EqualTo(expected.MalwareReleasedAt));
            Assert.That(actual.Version, Is.EqualTo(expected.Version));
            Assert.That(
                actual.File with { Ancestors = [], Tags = [] },
                Is.EqualTo(expected.File with { Ancestors = [], Tags = [] }));
            Assert.That(actual.File.Ancestors, Is.EqualTo(expected.File.Ancestors));
            Assert.That(actual.File.Tags, Is.EqualTo(expected.File.Tags));
        });
    }

    public static FileAnnotationSnapshot Annotation(
        string? previewKind = "IMAGE",
        bool hasThumbnail = true,
        params FileTagReadSnapshot[] tags) =>
        new(FileAnalysisStatus.Completed, new FileMetadataReadSnapshot(previewKind), hasThumbnail, tags);

    public static FileTagReadSnapshot Tag(long id, string name, string normalizedName, string color = "#0066AA") =>
        new(PublicId(700_000 + id), name, normalizedName, color);

    public static IError Error(string errorCode) => ReadError(errorCode);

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

    public static IEnumerable<Guid> InvalidPublicIds()
    {
        yield return Guid.Empty;
        yield return Guid.Parse("018f2f5c-78a9-4e31-a4ed-8e7c02f0f6e0");
        yield return Guid.Parse("018f2f5c-78a9-7e31-04ed-8e7c02f0f6e0");
    }
}
