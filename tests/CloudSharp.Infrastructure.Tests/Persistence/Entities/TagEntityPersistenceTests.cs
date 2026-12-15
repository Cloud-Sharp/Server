using CloudSharp.Core.Domain.Tags;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using CloudSharp.Infrastructure.Tests.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NUnit.Framework;
using static CloudSharp.Infrastructure.Tests.Persistence.Repositories.FolderRepositoryTestDatabase;

namespace CloudSharp.Infrastructure.Tests.Persistence.Entities;

[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class TagEntityPersistenceTests
{
    private readonly FolderRepositoryTestDatabase database = new("cloudsharp_tag_mapping_tests");

    [OneTimeSetUp]
    public Task OneTimeSetUp() => database.StartAsync();

    [SetUp]
    public Task SetUp() => database.ResetAsync();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await database.DisposeAsync();

    [Test]
    public async Task SaveChangesAsync_ShouldAllowTheSameActiveNameOnlyInDifferentSpaces()
    {
        await using var scope = database.CreateScope();
        var context = scope.Context;
        context.Tags.AddRange(UserTag(SpaceId, "Photos"), UserTag(OtherSpaceId, "Photos"));
        await context.SaveChangesAsync();

        context.Tags.Add(UserTag(SpaceId, "PHOTOS"));
        AssertPostgresViolation(context, PostgresErrorCodes.UniqueViolation, "ux_tags_space_name");
    }

    [Test]
    public async Task SaveChangesAsync_ShouldReleaseDeletedNameButKeepAutoTagKeyReserved()
    {
        await using var scope = database.CreateScope();
        var context = scope.Context;
        var tag = Tag.CreateForAutoTag(SpaceId, "magika:image", "Image", "#aAbBcC", CreatedAt).Value;
        Assert.That(tag.Delete(UpdatedAt).IsSuccess, Is.True);
        var entity = TagEntity.FromDomain(tag);
        context.Tags.Add(entity);
        await context.SaveChangesAsync();

        context.Tags.Add(UserTag(SpaceId, "IMAGE"));
        await context.SaveChangesAsync();
        var stored = (await context.Tags.AsNoTracking().SingleAsync(row => row.Id == entity.Id)).ToDomain();
        Assert.Multiple(() =>
        {
            Assert.That(stored.Id, Is.Positive);
            Assert.That(stored.PublicId, Is.EqualTo(tag.PublicId));
            Assert.That(stored.CreatedByUserId, Is.Null);
            Assert.That(stored.AutoTagKey, Is.EqualTo(tag.AutoTagKey));
            Assert.That(stored.Status, Is.EqualTo(TagStatus.Deleted));
            Assert.That(stored.DeletedAt, Is.EqualTo(UpdatedAt));
            Assert.That(stored.Version, Is.EqualTo(tag.Version));
        });

        context.Tags.Add(TagEntity.FromDomain(
            Tag.CreateForAutoTag(SpaceId, "magika:image", "Photos", "#abcdef", CreatedAt).Value));
        AssertPostgresViolation(context, PostgresErrorCodes.UniqueViolation, "ux_tags_space_auto_tag_key");
    }

    [Test]
    public async Task SaveChangesAsync_ShouldAllowReattachingAfterRemovalButRejectDuplicateLiveLinks()
    {
        var file = await database.InsertFileAsync(database.MountId, null, "photo.png");
        await using var scope = database.CreateScope();
        var context = scope.Context;
        var tag = UserTag(SpaceId, "Photos");
        context.Tags.Add(tag);
        await context.SaveChangesAsync();

        FileTagEntity Link(long? userId) => FileTagEntity.FromDomain(
            FileTag.Reconstitute(0, SpaceId, database.MountId, file.Id, tag.Id, userId, CreatedAt, null));

        var automatic = Link(null);
        context.FileTags.Add(automatic);
        await context.SaveChangesAsync();
        var removed = automatic.ToDomain();
        Assert.That(removed.Remove(UpdatedAt).IsSuccess, Is.True);
        automatic.UpdateFrom(removed);
        await context.SaveChangesAsync();

        context.FileTags.Add(Link(UserId));
        await context.SaveChangesAsync();
        var links = await context.FileTags.AsNoTracking().OrderBy(link => link.Id).ToListAsync();
        Assert.Multiple(() =>
        {
            Assert.That(links, Has.Count.EqualTo(2));
            Assert.That(links[0].ToDomain(), Is.EqualTo(removed).UsingPropertiesComparer());
            Assert.That(links[1].CreatedByUserId, Is.EqualTo(UserId));
            Assert.That(links[1].DeletedAt, Is.Null);
        });

        context.FileTags.Add(Link(null));
        AssertPostgresViolation(context, PostgresErrorCodes.UniqueViolation, "ux_file_tags_file_tag_live");
    }

    [TestCase(SpaceId, OtherSpaceId, false, "fk_file_tags_tag")]
    [TestCase(OtherSpaceId, OtherSpaceId, false, "fk_file_tags_mount")]
    [TestCase(SpaceId, SpaceId, true, "fk_file_tags_file")]
    public async Task SaveChangesAsync_ShouldRejectMismatchedSpaceOrMount(
        long linkSpaceId, long tagSpaceId, bool otherMount, string constraint)
    {
        var file = await database.InsertFileAsync(database.MountId, null, "photo.png");
        await using var scope = database.CreateScope();
        var context = scope.Context;
        var tag = UserTag(tagSpaceId, "Photos");
        context.Tags.Add(tag);
        await context.SaveChangesAsync();

        var mountId = otherMount ? database.OtherMountId : database.MountId;
        context.FileTags.Add(FileTagEntity.FromDomain(
            FileTag.Reconstitute(0, linkSpaceId, mountId, file.Id, tag.Id, UserId, CreatedAt, null)));
        AssertPostgresViolation(context, PostgresErrorCodes.ForeignKeyViolation, constraint);
    }

    private static TagEntity UserTag(long spaceId, string name) =>
        TagEntity.FromDomain(Tag.Create(spaceId, UserId, name, "#123ABC", CreatedAt).Value);

    private static void AssertPostgresViolation(AppDbContext context, string sqlState, string constraint)
    {
        var failure = Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        Assert.That(failure!.InnerException, Is.TypeOf<PostgresException>());
        var error = (PostgresException)failure.InnerException!;
        Assert.Multiple(() =>
        {
            Assert.That(error.SqlState, Is.EqualTo(sqlState));
            Assert.That(error.ConstraintName, Is.EqualTo(constraint));
        });
    }
}
