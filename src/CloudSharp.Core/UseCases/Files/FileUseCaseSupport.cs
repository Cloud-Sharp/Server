using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Core.UseCases.Files.Dtos;
using FluentResults;
using ContentFile = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.UseCases.Files;

internal static class FileUseCaseSupport
{
    private static readonly FileAnnotationSnapshot EmptyAnnotations = new(null, null, false, []);

    internal static Result<FileReadSnapshot> RequireVisible(
        FileReadSnapshot? snapshot,
        AuthorizedMountContext mount,
        Guid filePublicId)
    {
        if (snapshot is null
            || snapshot.File.PublicId != filePublicId
            || snapshot.File.MountId != mount.MountId
            || snapshot.File.SpaceId != mount.Space.SpaceId
            || snapshot.File.LifecycleStatus is ContentLifecycleStatus.Purging or ContentLifecycleStatus.Purged)
        {
            return Result.Fail<FileReadSnapshot>(CommonError.ResourceNotFound());
        }

        return Result.Ok(snapshot);
    }

    internal static async Task<Result<FileResultDto>> ReadResultAsync(
        AuthorizedMountContext mount,
        FileReadSnapshot snapshot,
        Guid? parentFolderPublicId,
        IReadOnlyList<ContentAncestorDto> ancestors,
        IFileAnnotationReader annotationReader,
        IMalwareScanPolicyReader scanPolicyReader,
        CancellationToken cancellationToken)
    {
        var fileResult = await ReadFileDtoAsync(
            snapshot.File,
            mount.Space.SpacePublicId,
            mount.MountPublicId,
            parentFolderPublicId,
            ancestors,
            annotationReader,
            scanPolicyReader,
            cancellationToken);
        return fileResult.IsFailed
            ? Result.Fail<FileResultDto>(fileResult.Errors)
            : Result.Ok(new FileResultDto(fileResult.Value, snapshot.File.Version));
    }

    internal static async Task<Result<FileDto>> ReadFileDtoAsync(
        ContentFile file,
        Guid spacePublicId,
        Guid mountPublicId,
        Guid? parentFolderPublicId,
        IReadOnlyList<ContentAncestorDto> ancestors,
        IFileAnnotationReader annotationReader,
        IMalwareScanPolicyReader scanPolicyReader,
        CancellationToken cancellationToken)
    {
        var annotationsResult = await annotationReader.ReadAsync([file.Id], cancellationToken);
        if (annotationsResult.IsFailed)
        {
            return Result.Fail<FileDto>(annotationsResult.Errors);
        }

        var scanPolicyResult = await scanPolicyReader.ReadAsync(cancellationToken);
        if (scanPolicyResult.IsFailed)
        {
            return Result.Fail<FileDto>(scanPolicyResult.Errors);
        }

        var annotations = GetAnnotationsOrEmpty(annotationsResult.Value, file.Id);
        var accessStatus = file.GetAccessStatus(scanPolicyResult.Value);
        var preview = FilePreviewPolicy.Evaluate(file.LifecycleStatus, accessStatus, annotations);

        return Result.Ok(new FileDto(
            file.PublicId,
            spacePublicId,
            mountPublicId,
            parentFolderPublicId,
            ancestors,
            file.Name,
            file.SizeBytes,
            file.MimeType,
            file.Sha256Checksum?.ToLowerInvariant(),
            file.LifecycleStatus,
            new FileScanDto(file.ScanStatus),
            accessStatus,
            preview,
            ProjectTags(annotations.Tags),
            file.CreatedAt,
            file.UpdatedAt));
    }

    internal static ContentError InvalidStatus() =>
        new(ErrorCodes.File.InvalidStatus, "Operation requires the file and its ancestors to be active.");

    internal static ContentError NameConflict() =>
        new(ErrorCodes.File.NameConflict, "The destination already contains an entry with this name.");

    internal static Result<T> TranslateDomainFailure<T>(IEnumerable<IError> errors)
    {
        var materialized = errors.ToArray();
        return materialized.Any(error => HasCode(error, ErrorCodes.Content.InvalidState))
            ? Result.Fail<T>(CommonError.RequestConflict())
            : Result.Fail<T>(materialized);
    }

    internal static Result<T> TranslatePersistenceFailure<T>(IEnumerable<IError> errors)
    {
        var materialized = errors.ToArray();
        return materialized.Any(error => HasCode(error, ErrorCodes.Content.NameConflict))
            ? Result.Fail<T>(NameConflict())
            : Result.Fail<T>(materialized);
    }

    internal static FileAnnotationSnapshot GetAnnotationsOrEmpty(
        IReadOnlyDictionary<long, FileAnnotationSnapshot> annotations,
        long fileId) =>
        annotations.TryGetValue(fileId, out var value) ? value : EmptyAnnotations;

    /// <summary>같은 Tag는 한 번만 담고, 출처 구분 없이 비교 이름과 PublicId 순서로 정렬한다.</summary>
    internal static IReadOnlyList<FileTagDto> ProjectTags(IEnumerable<FileTagReadSnapshot> tags) =>
        tags.DistinctBy(tag => tag.TagPublicId)
            .OrderBy(tag => tag.NormalizedName, StringComparer.Ordinal)
            .ThenBy(tag => tag.TagPublicId)
            .Select(tag => new FileTagDto(tag.TagPublicId, tag.Name, tag.Color))
            .ToArray();

    private static bool HasCode(IError error, string code) =>
        error.Metadata.TryGetValue(CloudSharpError.ErrorCodeMetadataKey, out var value)
        && Equals(value, code);
}
