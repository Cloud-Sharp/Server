using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Domain.Files;

namespace CloudSharp.Core.Policies.FileSafety;

/// <summary>접근이 허용된 파일의 내부 처리용 값이다. 저장소 정보와 내부 ID는 응답·로그에 포함하지 않는다.</summary>
internal sealed class FileAccessTarget
{
    internal long FileId { get; }
    internal Guid FilePublicId { get; }
    internal long SpaceId { get; }
    internal long MountId { get; }
    internal string Name { get; }
    internal long SizeBytes { get; }
    internal string? MimeType { get; }
    internal string? Sha256Checksum { get; }
    internal string StorageProvider { get; }
    internal string StorageObjectKey { get; }
    internal long Version { get; }
    internal IReadOnlyList<long> AncestorFolderIds { get; }
    internal FileAccessStatus AccessStatus { get; }
    internal bool MalwareWarning => AccessStatus is FileAccessStatus.Warning or FileAccessStatus.Restricted;

    internal FileAccessTarget(FileAccessReadSnapshot snapshot, FileAccessStatus accessStatus)
    {
        var file = snapshot.File;
        FileId = file.Id;
        FilePublicId = file.PublicId;
        SpaceId = file.SpaceId;
        MountId = file.MountId;
        Name = file.Name;
        SizeBytes = file.SizeBytes;
        MimeType = file.MimeType;
        Sha256Checksum = file.Sha256Checksum;
        StorageProvider = file.StorageProvider;
        StorageObjectKey = file.StorageObjectKey;
        Version = file.Version;
        AncestorFolderIds = Array.AsReadOnly(snapshot.Ancestors.Select(folder => folder.Id).ToArray());
        AccessStatus = accessStatus;
    }
}
