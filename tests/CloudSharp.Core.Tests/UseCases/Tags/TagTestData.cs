using CloudSharp.Core.Domain.Memberships;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Files.Dtos;
using CloudSharp.Core.UseCases.Tags.Dtos;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Tags;

internal static class TagTestData
{
    public const string TagName = "Important";
    public const string TagColor = "#AaBcDe";
    public const long TagId = 711;
    public static readonly Guid TagPublicId = PublicId(710_000 + TagId);

    public static AuthorizedSpaceContext AuthorizeSpace(
        SpacePermission permission = SpacePermission.TagsManage,
        SpaceStatus status = SpaceStatus.Active)
    {
        var actor = Actor();
        var snapshot = Owner(actor, status);
        var query = new SpaceAuthorizationQuery(
            actor,
            snapshot.Space.PublicId,
            [permission],
            permission == SpacePermission.SpaceView ? [SpaceStatus.Active, SpaceStatus.Archived] : [SpaceStatus.Active]);
        return SessionSpaceAuthorizationPolicy.Evaluate(query, snapshot).Value;
    }

    public static SpaceAuthorizationSnapshot FileTagManager(SpaceStatus status = SpaceStatus.Active) =>
        Member(Actor(), [Role(109, permissions:
            [SpacePermission.SpaceView, SpacePermission.MountView, SpacePermission.FilesRead, SpacePermission.TagsManage])],
            spaceStatus: status);

    public static AuthorizedMountContext AuthorizeReplacement()
    {
        var snapshot = FileTagManager();
        var mount = Mount(MountId);
        var query = new MountAuthorizationQuery(
            Actor(), snapshot.Space.PublicId, mount.PublicId,
            [SpacePermission.FilesRead], [SpaceStatus.Active], [MountStatus.Active]);
        return MountAuthorizationPolicy.Evaluate(query, snapshot, mount).Value;
    }

    public static Tag StoredTag(
        long id = TagId,
        long spaceId = SpaceId,
        string name = TagName,
        string color = TagColor,
        TagStatus status = TagStatus.Active,
        long version = 5,
        string? autoTagKey = null,
        long? createdByUserId = ActorUserId) =>
        Tag.Reconstitute(
            id, PublicId(710_000 + id), spaceId, createdByUserId, autoTagKey, name, name.ToUpperInvariant(), color,
            status, version, Now.AddDays(-3), Now.AddDays(-1), status == TagStatus.Deleted ? Now.AddDays(-1) : null);

    public static Tag Copy(Tag tag) =>
        Tag.Reconstitute(
            tag.Id, tag.PublicId, tag.SpaceId, tag.CreatedByUserId, tag.AutoTagKey, tag.Name, tag.NormalizedName,
            tag.Color, tag.Status, tag.Version, tag.CreatedAt, tag.UpdatedAt, tag.DeletedAt);

    public static TagDto TagDtoFor(Tag tag) =>
        new(tag.PublicId, tag.Name, tag.Color, tag.Status, tag.CreatedAt, tag.UpdatedAt);

    public static FileTagDto FileTagDtoFor(Tag tag) => new(tag.PublicId, tag.Name, tag.Color);
}
