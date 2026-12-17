using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.Files.Event;
using CloudSharp.Core.Domain.Folders;
using CloudSharp.Core.Domain.Folders.Event;
using CloudSharp.Core.Domain.Invites;
using CloudSharp.Core.Domain.Invites.Event;
using CloudSharp.Core.Domain.Memberships;
using CloudSharp.Core.Domain.Memberships.Event;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Mounts.Event;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Domain.Spaces.Event;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Core.Domain.Tags.Event;
using CloudSharp.Infrastructure.Persistence.DbContext;
using Microsoft.EntityFrameworkCore;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Infrastructure.Persistence.Transactions;

/// <summary>숫자 FK만 갖는 기존 쓰기 경로를 위해 등록 당시 참조 키를 복사한다.
/// 공개 ID가 이미 있는 경우 조회하지 않는다. 버전·상태·발생 시각은 다시 읽지 않는다.</summary>
internal sealed record OutboxReferences(long AggregateId, long SpaceId, long MountId = 0, long UserId = 0)
{
    public static OutboxReferences? From(AggregateRoot source) => source switch
    {
        SpaceMembership m => new(m.Id, m.SpaceId, UserId: m.UserId),
        SpaceInvite i => new(i.Id, i.SpaceId, UserId: i.CreatedByUserId),
        Space s => new(s.Id, s.Id, UserId: s.OwnerUserId),
        Mount m => new(m.Id, m.SpaceId),
        Tag t => new(t.Id, t.SpaceId),
        File f => new(f.Id, f.SpaceId, f.MountId, f.CreatedByUserId),
        Folder f => new(f.Id, f.SpaceId, f.MountId),
        _ => null,
    };

    public async ValueTask<IDomainEvent> ResolveAsync(AppDbContext db, IDomainEvent source, CancellationToken ct)
    {
        async ValueTask<Guid> SpaceAsync(Guid id) => id != Guid.Empty ? id :
            await db.Spaces.Where(x => x.Id == SpaceId).Select(x => x.PublicId).SingleAsync(ct);
        async ValueTask<Guid> MountAsync(Guid id) => id != Guid.Empty ? id :
            await db.Mounts.Where(x => x.Id == MountId).Select(x => x.PublicId).SingleAsync(ct);
        async ValueTask<Guid> UserAsync(Guid id) => id != Guid.Empty ? id :
            await db.Users.Where(x => x.Id == UserId).Select(x => x.PublicId).SingleAsync(ct);

        return source switch
        {
            SpaceOwnershipTransferred e => e with
            {
                PreviousOwnerPublicId = e.PreviousOwnerPublicId != Guid.Empty ? e.PreviousOwnerPublicId :
                    await (from s in db.Spaces join u in db.Users on s.OwnerUserId equals u.Id
                           where s.Id == SpaceId select u.PublicId).SingleAsync(ct),
                NewOwnerPublicId = await UserAsync(e.NewOwnerPublicId),
            },
            SpaceMemberJoined e => e with
            {
                SpacePublicId = await SpaceAsync(e.SpacePublicId),
                UserPublicId = await UserAsync(e.UserPublicId)
            },
            SpaceMemberActivated e => e with
            {
                SpacePublicId = await SpaceAsync(e.SpacePublicId),
                UserPublicId = await UserAsync(e.UserPublicId)
            },
            SpaceMemberSuspended e => e with
            {
                SpacePublicId = await SpaceAsync(e.SpacePublicId),
                UserPublicId = await UserAsync(e.UserPublicId)
            },
            SpaceMemberRolesReplaced e => e with
            {
                SpacePublicId = await SpaceAsync(e.SpacePublicId),
                UserPublicId = await UserAsync(e.UserPublicId)
            },
            SpaceMemberLeft e => e with
            {
                SpacePublicId = await SpaceAsync(e.SpacePublicId),
                UserPublicId = await UserAsync(e.UserPublicId)
            },
            SpaceMemberRemoved e => e with
            {
                SpacePublicId = await SpaceAsync(e.SpacePublicId),
                UserPublicId = await UserAsync(e.UserPublicId)
            },
            SpaceInviteAccepted e => e with
            {
                SpacePublicId = await SpaceAsync(e.SpacePublicId),
                InviterPublicId = await UserAsync(e.InviterPublicId)
            },
            MountCreated e => e with
            {
                SpacePublicId = await SpaceAsync(e.SpacePublicId)
            },
            MountUpdated e => e with
            {
                SpacePublicId = await SpaceAsync(e.SpacePublicId)
            },
            MountArchived e => e with
            {
                SpacePublicId = await SpaceAsync(e.SpacePublicId)
            },
            MountReactivated e => e with
            {
                SpacePublicId = await SpaceAsync(e.SpacePublicId)
            },
            MountPermissionsChanged e => e with
            {
                SpacePublicId = await SpaceAsync(e.SpacePublicId)
            },
            TagCreated e => e with
            {
                SpacePublicId = await SpaceAsync(e.SpacePublicId)
            },
            TagDeleted e => e with
            {
                SpacePublicId = await SpaceAsync(e.SpacePublicId)
            },
            TagUpdated e => e with
            {
                SpacePublicId = await SpaceAsync(e.SpacePublicId)
            },
            TagsMerged e => e with
            {
                SpacePublicId = await SpaceAsync(e.SpacePublicId)
            },
            FolderCreated e => e with
            {
                SpacePublicId = await SpaceAsync(e.SpacePublicId),
                MountPublicId = await MountAsync(e.MountPublicId)
            },
            FolderMoved e => e with
            {
                SpacePublicId = await SpaceAsync(e.SpacePublicId),
                MountPublicId = await MountAsync(e.MountPublicId)
            },
            FolderRenamed e => e with
            {
                SpacePublicId = await SpaceAsync(e.SpacePublicId),
                MountPublicId = await MountAsync(e.MountPublicId)
            },
            FileCreated e => e with
            {
                SpacePublicId = await SpaceAsync(e.SpacePublicId),
                MountPublicId = await MountAsync(e.MountPublicId)
            },
            FileRenamed e => e with
            {
                SpacePublicId = await SpaceAsync(e.SpacePublicId),
                MountPublicId = await MountAsync(e.MountPublicId)
            },
            FileMoved e => e with
            {
                SpacePublicId = await SpaceAsync(e.SpacePublicId),
                MountPublicId = await MountAsync(e.MountPublicId)
            },
            FileTagsChanged e => e with
            {
                SpacePublicId = await SpaceAsync(e.SpacePublicId),
                MountPublicId = await MountAsync(e.MountPublicId)
            },
            FileScanPassed e => e with
            {
                SpacePublicId = await SpaceAsync(e.SpacePublicId),
                MountPublicId = await MountAsync(e.MountPublicId)
            },
            FileScanFailed e => e with
            {
                SpacePublicId = await SpaceAsync(e.SpacePublicId),
                MountPublicId = await MountAsync(e.MountPublicId)
            },
            FileMalwareReleased e => e with
            {
                SpacePublicId = await SpaceAsync(e.SpacePublicId),
                MountPublicId = await MountAsync(e.MountPublicId),
                UploaderPublicId = await UserAsync(e.UploaderPublicId)
            },
            FileMalwareDetected e => e with
            {
                SpacePublicId = await SpaceAsync(e.SpacePublicId),
                MountPublicId = await MountAsync(e.MountPublicId),
                UploaderPublicId = await UserAsync(e.UploaderPublicId)
            },
            _ => source,
        };
    }
}
