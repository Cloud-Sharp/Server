using CloudSharp.Core.Domain.Tags;
using CloudSharp.Infrastructure.Persistence.Entities;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Entities;

[TestFixture]
public sealed class TagEntityMappingTests
{
    private static readonly DateTimeOffset CreatedAt = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset UpdatedAt = CreatedAt.AddHours(2);

    [TestCase(false)]
    [TestCase(true)]
    public void FromDomain_ShouldRoundTripTagWithoutRecomputingStoredValues(bool persisted)
    {
        var tag = persisted
            ? Tag.Reconstitute(31, Guid.CreateVersion7(), 3, null, "magika:image", "Photos", "STORED NAME",
                "#aAbBcC", TagStatus.Deleted, 9, CreatedAt, UpdatedAt, UpdatedAt)
            : Tag.Create(3, 7, "Photos", "#aAbBcC", CreatedAt).Value;

        var entity = TagEntity.FromDomain(tag);
        var restored = entity.ToDomain();

        Assert.Multiple(() =>
        {
            Assert.That(entity.Id, Is.EqualTo(tag.Id));
            Assert.That(restored, Is.Not.SameAs(tag));
            Assert.That(restored.DomainEvents, Is.Empty);
            Assert.That(tag.DomainEvents, Has.Count.EqualTo(persisted ? 0 : 1));
            tag.RemoveDomainEvents(tag.DomainEvents);
            Assert.That(restored, Is.EqualTo(tag).UsingPropertiesComparer());
        });
    }

    [TestCase(0L, null, false)]
    [TestCase(31L, 7L, true)]
    public void FromDomain_ShouldRoundTripFileTag(long id, long? createdByUserId, bool removed)
    {
        var link = FileTag.Reconstitute(id, 3, 5, 11, 13, createdByUserId, CreatedAt, removed ? UpdatedAt : null);

        var entity = FileTagEntity.FromDomain(link);
        var restored = entity.ToDomain();

        Assert.Multiple(() =>
        {
            Assert.That(entity.Id, Is.EqualTo(id));
            Assert.That(restored, Is.Not.SameAs(link));
            Assert.That(restored, Is.EqualTo(link).UsingPropertiesComparer());
        });
    }

    [Test]
    public void UpdateFrom_ShouldRetainTagIdAndClearOptionalValues()
    {
        var entity = new TagEntity { Id = 31, AutoTagKey = "magika:image", CreatedByUserId = 7, DeletedAt = UpdatedAt };
        var tag = Tag.Reconstitute(0, Guid.CreateVersion7(), 3, null, null, "Photos", "STORED NAME",
            "#abcdef", TagStatus.Active, 9, CreatedAt, UpdatedAt, null);

        entity.UpdateFrom(tag);

        Assert.Multiple(() =>
        {
            Assert.That(entity.Id, Is.EqualTo(31));
            Assert.That(entity.AutoTagKey, Is.Null);
            Assert.That(entity.CreatedByUserId, Is.Null);
            Assert.That(entity.DeletedAt, Is.Null);
            Assert.That(entity.Version, Is.EqualTo(tag.Version));
            Assert.That(entity.UpdatedAt, Is.EqualTo(tag.UpdatedAt));
        });
    }

    [Test]
    public void UpdateFrom_ShouldRetainLinkIdAndClearOptionalValues()
    {
        var entity = new FileTagEntity { Id = 37, CreatedByUserId = 7, DeletedAt = UpdatedAt };
        var link = FileTag.Reconstitute(0, 3, 5, 11, 13, null, CreatedAt, null);

        entity.UpdateFrom(link);

        Assert.Multiple(() =>
        {
            Assert.That(entity.Id, Is.EqualTo(37));
            Assert.That(entity.CreatedByUserId, Is.Null);
            Assert.That(entity.DeletedAt, Is.Null);
            Assert.That(entity.TagId, Is.EqualTo(link.TagId));
        });
    }
}
