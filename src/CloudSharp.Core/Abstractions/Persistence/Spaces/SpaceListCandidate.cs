using CloudSharp.Core.Policies.Authorization;

namespace CloudSharp.Core.Abstractions.Persistence.Spaces;

public sealed record SpaceListCandidate(
    SpaceAuthorizationSnapshot Authorization,
    Guid OwnerUserPublicId,
    string CursorAfter);
