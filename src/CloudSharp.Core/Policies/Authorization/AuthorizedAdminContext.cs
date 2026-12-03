using CloudSharp.Core.Common.Actors;
using CloudSharp.Core.Domain.Users;

namespace CloudSharp.Core.Policies.Authorization;

/// <summary>시스템 관리자 Session의 인증·인가를 마친 요청 범위의 행위자다.</summary>
public sealed class AuthorizedAdminContext
{
    public CurrentActor Actor { get; }

    public AuthorizedAdminContext(CurrentActor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (actor.ActorType != ActorType.Session || actor.SystemRole != SystemRole.SystemAdmin)
        {
            throw new ArgumentException("A system administrator session actor is required.", nameof(actor));
        }

        Actor = actor;
    }
}
