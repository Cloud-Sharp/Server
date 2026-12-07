namespace CloudSharp.Core.Domain.ShareLinks;

public enum ShareLinkTargetType
{
    File,
    Folder,
}

public sealed record ShareLinkTarget
{
    public long SpaceId { get; }
    public long MountId { get; }
    public ShareLinkTargetType Type { get; }
    public long? FileId { get; }
    public long? FolderId { get; }

    private ShareLinkTarget(long spaceId, long mountId, long targetId, ShareLinkTargetType type)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(spaceId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(mountId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(targetId);

        SpaceId = spaceId;
        MountId = mountId;
        Type = type;
        FileId = type == ShareLinkTargetType.File ? targetId : null;
        FolderId = type == ShareLinkTargetType.Folder ? targetId : null;
    }

    public static ShareLinkTarget File(long spaceId, long mountId, long fileId) =>
        new(spaceId, mountId, fileId, ShareLinkTargetType.File);

    public static ShareLinkTarget Folder(long spaceId, long mountId, long folderId) =>
        new(spaceId, mountId, folderId, ShareLinkTargetType.Folder);
}
