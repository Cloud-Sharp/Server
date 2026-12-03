namespace CloudSharp.Core.Domain.DirectoryEntries;

public enum ContentLifecycleStatus
{
    Active = 1,
    Trashing,
    Trashed,
    Purging,
    Purged,
    Restoring,
}
