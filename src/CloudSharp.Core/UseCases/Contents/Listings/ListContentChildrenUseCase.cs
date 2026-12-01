using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Core.UseCases.Files;
using CloudSharp.Core.UseCases.Folders;
using FluentResults;

namespace CloudSharp.Core.UseCases.Contents.Listings;

public sealed class ListContentChildrenUseCase : IUseCase<ListContentChildrenQuery, ContentEntryPageDto>
{
    private IFolderReader? FolderReader { get; }
    private IContentChildrenReader? ChildrenReader { get; }
    private IFileAnnotationReader? AnnotationReader { get; }
    private IMalwareScanPolicyReader? ScanPolicyReader { get; }

    public ListContentChildrenUseCase() { }

    public ListContentChildrenUseCase(
        IFolderReader folderReader,
        IContentChildrenReader childrenReader)
    {
        FolderReader = folderReader;
        ChildrenReader = childrenReader;
    }

    public ListContentChildrenUseCase(
        IFolderReader folderReader,
        IContentChildrenReader childrenReader,
        IFileAnnotationReader annotationReader,
        IMalwareScanPolicyReader scanPolicyReader)
        : this(folderReader, childrenReader)
    {
        AnnotationReader = annotationReader;
        ScanPolicyReader = scanPolicyReader;
    }

    public async Task<Result<ContentEntryPageDto>> ExecuteAsync(
        ListContentChildrenQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = new ListContentChildrenQueryValidator().Validate(query);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<ContentEntryPageDto>();
        }

        if (FolderReader is null || ChildrenReader is null)
        {
            return Result.Fail<ContentEntryPageDto>(CommonError.DependencyUnavailable());
        }

        long? parentFolderId = null;
        if (query.FolderPublicId is { } folderPublicId)
        {
            var readResult = await FolderReader.ReadAsync(query.Mount.MountId, folderPublicId, cancellationToken);
            if (readResult.IsFailed)
            {
                return Result.Fail<ContentEntryPageDto>(readResult.Errors);
            }

            var visibleResult = FolderUseCaseSupport.RequireVisible(readResult.Value, query.Mount, folderPublicId);
            if (visibleResult.IsFailed)
            {
                return Result.Fail<ContentEntryPageDto>(visibleResult.Errors);
            }

            var parent = visibleResult.Value.Folder;
            if (parent.Status != ContentLifecycleStatus.Active)
            {
                return Result.Fail<ContentEntryPageDto>(FolderUseCaseSupport.InvalidStatus());
            }

            parentFolderId = parent.Id;
        }

        var pageResult = await ChildrenReader.ReadAsync(
            query.Mount.Space.SpaceId,
            query.Mount.MountId,
            parentFolderId,
            query.Cursor,
            query.Limit,
            query.Type,
            query.Sort,
            query.Descending,
            cancellationToken);
        if (pageResult.IsFailed)
        {
            return Result.Fail<ContentEntryPageDto>(pageResult.Errors);
        }

        var page = pageResult.Value;
        if (page.Items.Count == 0)
        {
            return Result.Ok(new ContentEntryPageDto([], page.NextCursor));
        }

        var files = page.Items.OfType<FileEntryReadSnapshot>().ToArray();
        MalwareScanPolicy? scanPolicy = null;
        IReadOnlyDictionary<long, FileAnnotationSnapshot>? annotations = null;
        if (files.Length > 0)
        {
            if (AnnotationReader is null || ScanPolicyReader is null)
            {
                return Result.Fail<ContentEntryPageDto>(CommonError.DependencyUnavailable());
            }

            var scanPolicyResult = await ScanPolicyReader.ReadAsync(cancellationToken);
            if (scanPolicyResult.IsFailed)
            {
                return Result.Fail<ContentEntryPageDto>(scanPolicyResult.Errors);
            }

            var annotationsResult = await AnnotationReader.ReadAsync(
                files.Select(file => file.Id).ToArray(),
                cancellationToken);
            if (annotationsResult.IsFailed)
            {
                return Result.Fail<ContentEntryPageDto>(annotationsResult.Errors);
            }

            scanPolicy = scanPolicyResult.Value;
            annotations = annotationsResult.Value;
        }

        var items = new List<ContentEntryDto>(page.Items.Count);
        foreach (var snapshot in page.Items)
        {
            switch (snapshot)
            {
                case FolderEntryReadSnapshot folder:
                    items.Add(new FolderEntryDto(
                        folder.PublicId,
                        folder.ParentFolderPublicId,
                        folder.Name,
                        folder.LifecycleStatus,
                        folder.UpdatedAt));
                    break;

                case FileEntryReadSnapshot file:
                    var fileAnnotations = FileUseCaseSupport.GetAnnotationsOrEmpty(annotations!, file.Id);
                    var accessStatus = FileAccessPolicy.Evaluate(
                        file.ScanStatus,
                        file.MalwareReleasedAt,
                        scanPolicy!);
                    var preview = FilePreviewPolicy.Evaluate(file.LifecycleStatus, accessStatus, fileAnnotations);
                    items.Add(new FileEntryDto(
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
                        FileUseCaseSupport.ProjectTags(fileAnnotations.Tags)));
                    break;

                default:
                    throw new InvalidOperationException(
                        $"Unsupported content entry snapshot type: {snapshot.GetType().FullName}.");
            }
        }

        return Result.Ok(new ContentEntryPageDto(items, page.NextCursor));
    }
}
