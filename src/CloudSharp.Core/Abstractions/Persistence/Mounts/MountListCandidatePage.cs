namespace CloudSharp.Core.Abstractions.Persistence.Mounts;

public sealed record MountListCandidatePage(
    IReadOnlyList<MountListCandidate> Candidates,
    bool HasMore);
