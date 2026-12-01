using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.UseCases.Contents.Dtos;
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

    internal ListContentChildrenUseCase(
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

        if (page.Items.Any(item => item is FileEntryReadSnapshot)
            && (AnnotationReader is null || ScanPolicyReader is null))
        {
            return Result.Fail<ContentEntryPageDto>(CommonError.DependencyUnavailable());
        }

        throw new NotImplementedException("Content children snapshot projection is pending.");
    }
}
