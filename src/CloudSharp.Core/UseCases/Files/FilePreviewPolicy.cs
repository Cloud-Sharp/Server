using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.UseCases.Files.Dtos;

namespace CloudSharp.Core.UseCases.Files;

internal static class FilePreviewPolicy
{
    internal static FilePreviewDto Evaluate(
        ContentLifecycleStatus lifecycleStatus,
        FileAccessStatus accessStatus,
        FileAnnotationSnapshot annotations)
    {
        ArgumentNullException.ThrowIfNull(annotations);

        if (lifecycleStatus != ContentLifecycleStatus.Active
            || accessStatus is FileAccessStatus.Restricted or FileAccessStatus.Quarantined)
        {
            return new FilePreviewDto(FilePreviewStatus.Blocked, null, false);
        }

        var thumbnailAvailable = annotations.HasAppliedThumbnail;
        if (annotations.AppliedMetadata is { } metadata)
        {
            return metadata.PreviewKind is null
                ? new FilePreviewDto(FilePreviewStatus.Unsupported, null, thumbnailAvailable)
                : new FilePreviewDto(FilePreviewStatus.Available, metadata.PreviewKind, thumbnailAvailable);
        }

        var status = annotations.LatestMetadataStatus == FileAnalysisStatus.Failed
            ? FilePreviewStatus.Failed
            : FilePreviewStatus.Pending;
        return new FilePreviewDto(status, null, thumbnailAvailable);
    }
}
