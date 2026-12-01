namespace CloudSharp.Core.Domain.Files;

internal static class FileAccessPolicy
{
    internal static FileAccessStatus Evaluate(
        FileScanStatus scanStatus,
        DateTimeOffset? malwareReleasedAt,
        MalwareScanPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);

        if (!policy.Enabled || scanStatus != FileScanStatus.Malicious || malwareReleasedAt is not null)
        {
            return FileAccessStatus.Available;
        }

        return policy.ResponseLevel switch
        {
            MalwareResponseLevel.Warn => FileAccessStatus.Warning,
            MalwareResponseLevel.Restrict => FileAccessStatus.Restricted,
            MalwareResponseLevel.Quarantine => FileAccessStatus.Quarantined,
            _ => throw new ArgumentOutOfRangeException(nameof(policy), policy.ResponseLevel, "Unknown malware response level."),
        };
    }
}
