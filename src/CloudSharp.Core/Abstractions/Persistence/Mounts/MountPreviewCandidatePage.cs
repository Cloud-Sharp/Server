namespace CloudSharp.Core.Abstractions.Persistence.Mounts;

public sealed record MountPreviewCandidatePage(
    IReadOnlyList<MountPreviewCandidate> Candidates,
    bool HasMore);
