using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Folders;
using CloudSharp.Infrastructure.Persistence.Entities;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Entities;

[TestFixture]
public sealed class FolderEntityMappingTests
{
    private static readonly Guid PublicId = new("019a9808-68b2-7000-8000-000000000002");
    private static readonly DateTimeOffset CreatedAt = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset TrashedAt = CreatedAt.AddHours(1);
    private static readonly DateTimeOffset UpdatedAt = CreatedAt.AddHours(2);

    [TestCase(0L, ContentLifecycleStatus.Active)]
    [TestCase(31L, ContentLifecycleStatus.Purged)]
    public void FromDomain_ShouldRoundTripBothRowsWithoutChangingStoredValues(long id, ContentLifecycleStatus status)
    {
        var hasTrashState = status == ContentLifecycleStatus.Purged;
        var folder = Folder.Reconstitute(
            id, PublicId, 3, 5, hasTrashState ? 13 : null, 7, "Display name", "STORED COMPARISON NAME", status,
            hasTrashState ? 17 : null, 9, CreatedAt, UpdatedAt, hasTrashState ? TrashedAt : null,
            hasTrashState ? UpdatedAt : null);

        var entity = FolderEntity.FromDomain(folder);
        var restored = entity.ToDomain();

        Assert.Multiple(() =>
        {
            Assert.That(entity.Entry.EntryType, Is.EqualTo(DirectoryEntryType.Folder));
            Assert.That(entity.Entry.Id, Is.EqualTo(id));
            Assert.That(entity.Entry.MountId, Is.EqualTo(folder.MountId));
            Assert.That(restored, Is.Not.SameAs(folder));
            Assert.That(restored.Id, Is.EqualTo(id));
            Assert.That(restored.PublicId, Is.EqualTo(folder.PublicId));
            Assert.That(restored.SpaceId, Is.EqualTo(folder.SpaceId));
            Assert.That(restored.MountId, Is.EqualTo(folder.MountId));
            Assert.That(restored.ParentFolderId, Is.EqualTo(folder.ParentFolderId));
            Assert.That(restored.CreatedByUserId, Is.EqualTo(folder.CreatedByUserId));
            Assert.That(restored.Name, Is.EqualTo(folder.Name));
            Assert.That(restored.NormalizedName, Is.EqualTo(folder.NormalizedName));
            Assert.That(restored.Status, Is.EqualTo(folder.Status));
            Assert.That(restored.TrashOperationId, Is.EqualTo(folder.TrashOperationId));
            Assert.That(restored.Version, Is.EqualTo(folder.Version));
            Assert.That(restored.CreatedAt, Is.EqualTo(folder.CreatedAt));
            Assert.That(restored.UpdatedAt, Is.EqualTo(folder.UpdatedAt));
            Assert.That(restored.TrashedAt, Is.EqualTo(folder.TrashedAt));
            Assert.That(restored.PurgedAt, Is.EqualTo(folder.PurgedAt));
        });
    }

    [Test]
    public void UpdateFrom_ShouldRetainBothIdsAndClearOptionalValuesInTheSameEntry()
    {
        var folder = Folder.Reconstitute(31, PublicId, 3, 5, 13, 7, "Stored", "STORED",
            ContentLifecycleStatus.Purged, 17, 9, CreatedAt, UpdatedAt, TrashedAt, UpdatedAt);
        var entity = FolderEntity.FromDomain(folder);
        var trackedEntry = entity.Entry;
        var active = Folder.Reconstitute(0, PublicId, 3, 5, null, 7, "Root", "ROOT",
            ContentLifecycleStatus.Active, null, 10, CreatedAt, UpdatedAt.AddHours(1), null, null);

        entity.UpdateFrom(active);

        Assert.Multiple(() =>
        {
            Assert.That(entity.Id, Is.EqualTo(31));
            Assert.That(entity.Entry, Is.SameAs(trackedEntry));
            Assert.That(trackedEntry.Id, Is.EqualTo(31));
            Assert.That(trackedEntry.ParentFolderId, Is.Null);
            Assert.That(trackedEntry.TrashOperationId, Is.Null);
            Assert.That(trackedEntry.TrashedAt, Is.Null);
            Assert.That(trackedEntry.PurgedAt, Is.Null);
            Assert.That(trackedEntry.Version, Is.EqualTo(active.Version));
            Assert.That(trackedEntry.UpdatedAt, Is.EqualTo(active.UpdatedAt));
        });
    }
}
