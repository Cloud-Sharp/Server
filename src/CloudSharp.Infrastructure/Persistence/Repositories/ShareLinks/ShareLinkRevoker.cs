using System.Text.Json;
using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Domain.ShareLinks.Event;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using FluentResults;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.Repositories.ShareLinks;

internal sealed class ShareLinkRevoker(AppDbContext db, IShareLinkWriter writer) : IShareLinkRevoker
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<Result> RevokeForPurgedTargetsAsync(
        IReadOnlyCollection<ShareLinkTarget> targets, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targets);
        db.RequireTransaction(cancellationToken);

        // RP-85는 링크마다 추적 중인 행을 찾고, 그때마다 EF가 추적 중인 모든 행을 다시 비교해 비용이 링크 수의 제곱으로 는다.
        // RP-85가 바꾼 열을 직접 표시하므로 등록하는 동안에는 감지를 끈다. 저장할 때의 감지는 그대로 한 번 돈다.
        var autoDetectChanges = db.ChangeTracker.AutoDetectChangesEnabled;
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        try
        {
            return await RevokeAsync(targets, now, cancellationToken);
        }
        finally
        {
            db.ChangeTracker.AutoDetectChangesEnabled = autoDetectChanges;
        }
    }

    private async Task<Result> RevokeAsync(
        IReadOnlyCollection<ShareLinkTarget> targets, DateTimeOffset now, CancellationToken cancellationToken)
    {
        foreach (var group in targets.GroupBy(t => (t.SpaceId, t.MountId)))
        {
            var files = group.Select(t => t.FileId).OfType<long>().Distinct().ToArray();
            var folders = group.Select(t => t.FolderId).OfType<long>().Distinct().ToArray();
            var (spaceId, mountId) = group.Key;
            // 같은 트랜잭션에서 대상이 다시 들어오면 이미 폐기한 추적 행을 재사용한다.
            var links = await db.ExecuteReadAsync((context, ct) =>
                (from link in context.ShareLinks.AsTracking()
                 join space in context.Spaces on link.SpaceId equals space.Id
                 join mount in context.Mounts on link.MountId equals mount.Id
                 join target in context.DirectoryEntries
                     on new { Id = link.FileId ?? link.FolderId, link.MountId }
                     equals new { Id = (long?)target.Id, target.MountId }
                 where link.SpaceId == spaceId && link.MountId == mountId
                     && (link.Status == ShareLinkStatus.Active || link.Status == ShareLinkStatus.Disabled)
                     && (link.ExpiresAt == null || link.ExpiresAt > now)
                     && ((link.FileId.HasValue && files.Contains(link.FileId.Value))
                         || (link.FolderId.HasValue && folders.Contains(link.FolderId.Value)))
                 orderby link.Id
                 select new
                 {
                     Link = link,
                     Space = space.PublicId,
                     Mount = mount.PublicId,
                     Target = target.PublicId,
                 })
                .ToListAsync(ct), cancellationToken);
            if (links.IsFailed) return Result.Fail(links.Errors);

            foreach (var item in links.Value)
            {
                var link = item.Link.ToDomain(new(item.Space, item.Mount));
                var version = link.Version;
                var revoked = link.Revoke(now, ShareLinkRevocationReason.TargetPurged);
                if (revoked.IsFailed) return revoked;
                if (version == link.Version) continue;
                var update = await writer.UpdateAsync(link, version, cancellationToken);
                if (update.IsFailed) return update;

                db.AuditEvents.Add(new AuditEventEntity
                {
                    EventId = Guid.CreateVersion7(),
                    EventType = "SHARE_LINK_REVOKED",
                    ActorType = AuditActorType.System,
                    ActorUserId = null,
                    ActorPublicId = null,
                    SubjectType = "SHARE_LINK",
                    SubjectPublicId = link.PublicId,
                    SpaceId = link.SpaceId,
                    SpacePublicId = item.Space,
                    Outcome = AuditOutcome.Success,
                    MetadataJson = JsonSerializer.Serialize(new Metadata(
                        item.Mount,
                        link.Target.Type == ShareLinkTargetType.File ? "FILE" : "FOLDER",
                        item.Target,
                        "TARGET_PURGED"), JsonOptions),
                    OccurredAt = now,
                    CreatedAt = DateTimeOffset.UtcNow,
                });
            }
        }
        return Result.Ok();
    }

    private sealed record Metadata(Guid MountPublicId, string TargetType, Guid TargetPublicId, string Reason);
}
