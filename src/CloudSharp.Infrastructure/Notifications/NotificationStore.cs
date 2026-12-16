using System.Text.Json;
using CloudSharp.Core.Domain.Memberships;
using CloudSharp.Core.Domain.Users;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases.Notifications;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using FluentResults;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Notifications;

internal sealed class NotificationStore(AppDbContext db) : INotificationStore
{
    public Task<Result<bool>> ContainsAsync(
        long userId, long position, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.ExecuteReadAsync((context, ct) => context.Set<NotificationEntity>().AnyAsync(n =>
            n.RecipientUserId == userId && n.Id == position && (n.ExpiresAt == null || n.ExpiresAt > now), ct),
            cancellationToken);

    public Task<Result<IReadOnlyList<InboxItem>>> ReadAfterAsync(
        long userId, long position, DateTimeOffset now, int limit, CancellationToken cancellationToken) =>
        db.ExecuteReadAsync<AppDbContext, IReadOnlyList<InboxItem>>(async (context, ct) =>
            await context.Set<NotificationEntity>().AsNoTracking()
                .Where(n => n.RecipientUserId == userId && n.Id > position && (n.ExpiresAt == null || n.ExpiresAt > now))
                .OrderBy(n => n.Id).Take(limit)
                .Select(n => new InboxItem(n.Id, n.PublicId, n.Type)).ToListAsync(ct), cancellationToken);

    public async Task<Result> StageAsync(
        StreamEvent source, NotificationPlan plan, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var spacePublicId = source.AggregateType == "Space" ? source.AggregatePublicId : source.Payload.SpacePublicId;
        var read = await db.ExecuteReadAsync(async (context, ct) =>
        {
            var space = await context.Spaces.AsNoTracking().Where(s => s.PublicId == spacePublicId)
                .Select(s => new { s.Id, s.OwnerUserId }).SingleOrDefaultAsync(ct);
            var users = context.Users.AsNoTracking().Where(u => u.Status == UserStatus.Active);
            var direct = plan.Users;
            var recipients = users.Where(u => direct.Contains(u.PublicId)).Select(u => u.Id);
            if (plan.Audience is Audience.SystemAdmins or Audience.SpaceAndSystemAdmins)
            {
                recipients = recipients.Union(users.Where(u => u.SystemRole == SystemRole.SystemAdmin).Select(u => u.Id));
            }
            if (space is not null && plan.Audience is Audience.SpaceAndSystemAdmins or Audience.SpaceMembers)
            {
                var members = context.SpaceMemberships.Where(m =>
                    m.SpaceId == space.Id && m.Status == SpaceMembershipStatus.Active);
                if (plan.Audience == Audience.SpaceAndSystemAdmins)
                {
                    members = members.Where(m => context.SpaceMembershipRoles.Any(a => a.MembershipId == m.Id
                        && a.SpaceId == m.SpaceId && context.SpaceRoles.Any(r => r.Id == a.RoleId
                            && r.SpaceId == m.SpaceId && r.SystemKey == SpaceRoleSystemKey.Admin && r.DeletedAt == null)));
                }

                recipients = recipients.Union(users.Where(u => u.Id == space.OwnerUserId
                    || members.Any(m => m.UserId == u.Id)).Select(u => u.Id));
            }

            // 같은 사용자의 ID 발급과 커밋 순서를 일치시킨다. 수신자가 겹쳐도 같은 순서로 잠근다.
            var ids = await recipients.Distinct().OrderBy(id => id).ToArrayAsync(ct);
            if (ids.Length > 0)
            {
                await context.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT id FROM users WHERE id = ANY({ids}) ORDER BY id FOR NO KEY UPDATE", ct);
            }
            var existing = await context.Set<NotificationEntity>()
                .Where(n => n.SourceEventId == source.EventId && n.Type == plan.Type && ids.Contains(n.RecipientUserId))
                .Select(n => n.RecipientUserId).ToListAsync(ct);
            return (SpaceId: space?.Id, Recipients: ids.Except(existing).ToArray());
        }, cancellationToken);

        if (read.IsFailed)
        {
            return Result.Fail(read.Errors);
        }

        var snapshot = JsonSerializer.Serialize(new
        {
            spacePublicId,
            source.Payload.MountPublicId,
            source.AggregatePublicId,
        }, JsonSerializerOptions.Web);
        foreach (var recipient in read.Value.Recipients)
        {
            db.Add(new NotificationEntity
            {
                PublicId = Guid.CreateVersion7(now),
                RecipientUserId = recipient,
                SourceEventId = source.EventId,
                Type = plan.Type,
                PayloadVersion = 1,
                PayloadJson = snapshot,
                SpaceId = read.Value.SpaceId,
                AggregateType = source.AggregateType,
                AggregatePublicId = source.AggregatePublicId,
                OccurredAt = source.OccurredAt,
                CreatedAt = now,
                ExpiresAt = now.AddDays(90),
            });
        }
        return Result.Ok();
    }
}
