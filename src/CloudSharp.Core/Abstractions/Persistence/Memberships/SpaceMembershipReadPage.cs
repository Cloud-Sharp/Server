namespace CloudSharp.Core.Abstractions.Persistence.Memberships;

public sealed record SpaceMembershipReadPage(
    IReadOnlyList<SpaceMembershipReadSnapshot> Items,
    string? NextCursor);
