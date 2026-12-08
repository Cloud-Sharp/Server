using CloudSharp.Core.Domain.Mounts;

namespace CloudSharp.Core.Abstractions.Persistence.Mounts;

public sealed record MountOverwriteSnapshot(
    MountPermissionOverwrite Overwrite,
    Guid TargetPublicId);
