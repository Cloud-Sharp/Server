namespace CloudSharp.Core.Abstractions.Persistence.Mounts;

public sealed record MountOverwritePage(
    IReadOnlyList<MountOverwriteSnapshot> Overwrites,
    string? NextCursor);
