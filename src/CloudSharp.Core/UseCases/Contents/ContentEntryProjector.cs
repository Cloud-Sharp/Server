using System.Collections.Frozen;
using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Core.UseCases.Files;
using FluentResults;

namespace CloudSharp.Core.UseCases.Contents;

internal static class ContentEntryProjector
{
    internal static async Task<Result<IReadOnlyList<ContentEntryDto>>> ProjectAsync(
        IReadOnlyList<ContentEntryReadSnapshot> snapshots,
        IFileAnnotationReader? annotationReader,
        IMalwareScanPolicyReader? scanPolicyReader,
        CancellationToken cancellationToken)
    {
        var fileIds = snapshots.OfType<FileEntryReadSnapshot>().Select(file => file.Id).Distinct().ToArray();
        var scanPolicy = MalwareScanPolicy.Default;
        IReadOnlyDictionary<long, FileAnnotationSnapshot> annotations = FrozenDictionary<long, FileAnnotationSnapshot>.Empty;
        if (fileIds.Length > 0)
        {
            if (annotationReader is null || scanPolicyReader is null)
            {
                return Result.Fail<IReadOnlyList<ContentEntryDto>>(CommonError.DependencyUnavailable());
            }

            var scanPolicyResult = await scanPolicyReader.ReadAsync(cancellationToken);
            if (scanPolicyResult.IsFailed)
            {
                return Result.Fail<IReadOnlyList<ContentEntryDto>>(scanPolicyResult.Errors);
            }

            var annotationsResult = await annotationReader.ReadAsync(fileIds, cancellationToken);
            if (annotationsResult.IsFailed)
            {
                return Result.Fail<IReadOnlyList<ContentEntryDto>>(annotationsResult.Errors);
            }

            scanPolicy = scanPolicyResult.Value;
            annotations = annotationsResult.Value;
        }

        var items = new ContentEntryDto[snapshots.Count];
        for (var index = 0; index < snapshots.Count; index++)
        {
            var snapshot = snapshots[index];
            items[index] = snapshot switch
            {
                FolderEntryReadSnapshot folder => new FolderEntryDto(
                    folder.PublicId, folder.ParentFolderPublicId, folder.Name, folder.LifecycleStatus, folder.UpdatedAt),
                FileEntryReadSnapshot file => ToFileDto(file, scanPolicy, annotations),
                _ => throw new InvalidOperationException(
                    $"Unsupported content entry snapshot type: {snapshot.GetType().FullName}."),
            };
        }

        return Result.Ok<IReadOnlyList<ContentEntryDto>>(items);
    }

    private static FileEntryDto ToFileDto(
        FileEntryReadSnapshot file,
        MalwareScanPolicy scanPolicy,
        IReadOnlyDictionary<long, FileAnnotationSnapshot> annotations)
    {
        var fileAnnotations = FileUseCaseSupport.GetAnnotationsOrEmpty(annotations, file.Id);
        var accessStatus = FileAccessPolicy.Evaluate(file.ScanStatus, file.MalwareReleasedAt, scanPolicy);
        var preview = FilePreviewPolicy.Evaluate(file.LifecycleStatus, accessStatus, fileAnnotations);

        return new FileEntryDto(
            file.PublicId,
            file.ParentFolderPublicId,
            file.Name,
            file.LifecycleStatus,
            file.UpdatedAt,
            file.SizeBytes,
            file.MimeType,
            file.ScanStatus,
            accessStatus,
            preview.Status,
            FileUseCaseSupport.ProjectTags(fileAnnotations.Tags));
    }
}
