namespace CloudSharp.Core.Abstractions.Persistence.Mounts;

public sealed record MountPreviewCandidate(
    MountPreviewUserSnapshot Subject,
    string CursorAfter);
