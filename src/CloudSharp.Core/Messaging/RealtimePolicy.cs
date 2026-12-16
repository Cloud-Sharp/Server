using CloudSharp.Core.Abstractions.Auth;
using CloudSharp.Core.Abstractions.Persistence.Spaces;
using CloudSharp.Core.Common.Actors;
using CloudSharp.Core.Domain.Memberships;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Policies.Authorization;

namespace CloudSharp.Core.Messaging;

/// <summary>화면 재조회에 쓰는 식별자만 외부에 보낸다. Stream payload를 그대로 전달하지 않는다.</summary>
public sealed record ScreenSignal(string Name, Guid SpacePublicId, Guid? MountPublicId = null, Guid? FilePublicId = null);

public sealed class RealtimePolicy(ISpaceAuthorizationReader spaces, IMountAuthorizationService mounts)
{
    private static readonly SpaceStatus[] Spaces = [SpaceStatus.Active, SpaceStatus.Archived];
    private static readonly MountStatus[] Mounts = [MountStatus.Active, MountStatus.Archived];

    public async Task<IReadOnlyList<ScreenSignal>> ResolveAsync(
        CurrentActor actor, StreamEvent message, CancellationToken ct)
    {
        if (actor.ActorType != ActorType.Session
            || !EventCatalog.Routes.TryGetValue(message.EventType, out var route)
            || route.Screen == ScreenUpdate.None || !EventCatalog.IsValid(message, route))
        {
            return [];
        }

        var p = message.Payload;
        var space = (message.AggregateType == "Space" ? message.AggregatePublicId : p.SpacePublicId)!.Value;
        if (route.Screen == ScreenUpdate.MemberAccess)
        {
            // 정지·제거된 당사자도 자신이 사용하던 Space를 화면에서 지울 수 있어야 한다.
            return p.UserPublicId == actor.UserPublicId ? [new("space.access.changed", space)] : [];
        }

        if (route.Screen is ScreenUpdate.Access or ScreenUpdate.Mounts or ScreenUpdate.Tags)
        {
            var snapshot = await spaces.ReadAsync(space, actor.UserId, ct);
            if (snapshot.IsFailed || snapshot.Value is not { } current)
            {
                return [];
            }
            if (message.EventType == "SpaceDeletionStarted")
            {
                return current.Space.OwnerUserId == actor.UserId
                    || current.Membership?.Status == SpaceMembershipStatus.Active
                    ? [new("space.access.changed", space)] : [];
            }
            var access = SessionSpaceAuthorizationPolicy.Evaluate(new SpaceAuthorizationQuery(actor, space,
                route.Screen == ScreenUpdate.Tags ? [SpacePermission.SpaceView] : [], Spaces), current);
            if (access.IsFailed)
            {
                return [];
            }
            return route.Screen switch
            {
                ScreenUpdate.Mounts => [new("mounts.changed", space)],
                ScreenUpdate.Tags => [new("tags.changed", space)],
                _ => [new("space.access.changed", space)],
            };
        }

        var mount = p.MountPublicId!.Value;
        var permission = await mounts.AuthorizeAsync(new MountAuthorizationQuery(
            actor, space, mount, [SpacePermission.FilesRead], Spaces, Mounts), ct);
        if (permission.IsFailed)
        {
            return [];
        }

        return route.Screen switch
        {
            ScreenUpdate.Contents => [new("contents.changed", space, mount)],
            ScreenUpdate.Scan => [new("file.scan.changed", space, mount, message.AggregatePublicId)],
            ScreenUpdate.Analysis => [new("file.analysis.changed", space, mount, p.FilePublicId)],
            ScreenUpdate.Tree => [new("contents.changed", space, mount), new("trash.changed", space, mount)],
            ScreenUpdate.Trash => [new("trash.changed", space, mount)],
            ScreenUpdate.Shares when permission.Value.Space.EffectivePermissions.Contains(SpacePermission.SharesView)
                => [new("share-links.changed", space, mount)],
            _ => [],
        };
    }
}
