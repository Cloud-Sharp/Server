namespace CloudSharp.Core.UseCases.Files.Dtos;

public sealed record FilePreviewDto(FilePreviewStatus Status, string? Kind, bool ThumbnailAvailable);

public enum FilePreviewStatus
{
    Pending = 1,
    Available,
    Unsupported,
    Failed,
    Blocked,
}
