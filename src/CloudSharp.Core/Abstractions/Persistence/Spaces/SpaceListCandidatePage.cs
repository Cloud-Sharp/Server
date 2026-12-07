namespace CloudSharp.Core.Abstractions.Persistence.Spaces;

public sealed record SpaceListCandidatePage(
    IReadOnlyList<SpaceListCandidate> Candidates,
    bool HasMore);
