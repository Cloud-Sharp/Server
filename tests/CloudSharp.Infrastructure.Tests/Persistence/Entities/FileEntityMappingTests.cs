using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Infrastructure.Persistence.Entities;
using NUnit.Framework;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Infrastructure.Tests.Persistence.Entities;

[TestFixture]
public sealed class FileEntityMappingTests
{
    private const string Checksum = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private static readonly Guid PublicId = new("019a9808-68b2-7000-8000-000000000003");
    private static readonly DateTimeOffset CreatedAt = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset UpdatedAt = CreatedAt.AddHours(3);

    [TestCase(false)]
    [TestCase(true)]
    public void FromDomain_ShouldRoundTripTheFileAndItsDirectoryEntry(bool persisted)
    {
        var file = persisted
            ? StoredFile()
            : File.Create(3, 5, null, 7, "New file", "local", "new-object", 0, false, CreatedAt).Value;

        var entity = FileEntity.FromDomain(file);
        var restored = entity.ToDomain();

        Assert.Multiple(() =>
        {
            Assert.That(entity.Entry.EntryType, Is.EqualTo(DirectoryEntryType.File));
            Assert.That(entity.Id, Is.EqualTo(file.Id));
            Assert.That(entity.Entry.Id, Is.EqualTo(file.Id));
            Assert.That(entity.Entry.MountId, Is.EqualTo(file.MountId));
            Assert.That(entity.LatestMetadataAnalysisId, Is.Null);
            Assert.That(entity.LatestThumbnailAnalysisId, Is.Null);
            Assert.That(restored, Is.Not.SameAs(file));
            Assert.That(restored.DomainEvents, Is.Empty);
            Assert.That(file.DomainEvents, Has.Count.EqualTo(persisted ? 0 : 1));
            file.RemoveDomainEvents(file.DomainEvents);
            Assert.That(restored, Is.EqualTo(file).UsingPropertiesComparer());
        });
    }

    [Test]
    public void UpdateFrom_ShouldCopyStateAndRetainKeysStorageMetadataAndAnalysisReferences()
    {
        var stored = StoredFile();
        var entity = FileEntity.FromDomain(stored);
        var trackedEntry = entity.Entry;
        entity.LatestMetadataAnalysisId = 21;
        entity.LatestThumbnailAnalysisId = 22;
        var active = File.Reconstitute(
            0, PublicId, 3, 5, null, 7, "At root", "STORED ROOT", "local", "other-object", 0, null, null,
            ContentLifecycleStatus.Active, FileScanStatus.Skipped, null, null, 10, CreatedAt, UpdatedAt.AddHours(1),
            null, null);

        entity.UpdateFrom(active);

        Assert.Multiple(() =>
        {
            Assert.That(entity.Id, Is.EqualTo(stored.Id));
            Assert.That(entity.MountId, Is.EqualTo(stored.MountId));
            Assert.That(entity.Entry, Is.SameAs(trackedEntry));
            Assert.That(trackedEntry.Id, Is.EqualTo(stored.Id));
            Assert.That(trackedEntry.MountId, Is.EqualTo(stored.MountId));
            Assert.That(trackedEntry.Name, Is.EqualTo(active.Name));
            Assert.That(trackedEntry.NormalizedName, Is.EqualTo(active.NormalizedName));
            Assert.That(trackedEntry.Status, Is.EqualTo(active.LifecycleStatus));
            Assert.That(trackedEntry.ParentFolderId, Is.Null);
            Assert.That(trackedEntry.TrashOperationId, Is.Null);
            Assert.That(trackedEntry.TrashedAt, Is.Null);
            Assert.That(trackedEntry.PurgedAt, Is.Null);
            Assert.That(trackedEntry.Version, Is.EqualTo(active.Version));
            Assert.That(trackedEntry.UpdatedAt, Is.EqualTo(active.UpdatedAt));
            Assert.That(entity.ScanStatus, Is.EqualTo(active.ScanStatus));
            Assert.That(entity.MalwareReleasedAt, Is.Null);
            Assert.That(entity.StorageProvider, Is.EqualTo(stored.StorageProvider));
            Assert.That(entity.StorageObjectKey, Is.EqualTo(stored.StorageObjectKey));
            Assert.That(entity.SizeBytes, Is.EqualTo(stored.SizeBytes));
            Assert.That(entity.MimeType, Is.EqualTo(stored.MimeType));
            Assert.That(entity.Sha256Checksum, Is.EqualTo(stored.Sha256Checksum));
            Assert.That(entity.LatestMetadataAnalysisId, Is.EqualTo(21L));
            Assert.That(entity.LatestThumbnailAnalysisId, Is.EqualTo(22L));
        });
    }

    [Test]
    public void ToDomain_ShouldRejectAFolderDirectoryEntry()
    {
        var entity = FileEntity.FromDomain(StoredFile());
        entity.Entry.EntryType = DirectoryEntryType.Folder;

        Assert.Throws<InvalidOperationException>(() => entity.ToDomain());
    }

    private static File StoredFile() => File.Reconstitute(
        31, PublicId, 3, 5, 13, 7, "Report.pdf", "STORED COMPARISON NAME", "test-storage", "stored-object", 204800,
        "application/pdf", Checksum, ContentLifecycleStatus.Purged, FileScanStatus.Malicious, CreatedAt.AddHours(1),
        17, 9, CreatedAt, UpdatedAt, CreatedAt.AddHours(2), UpdatedAt);
}
