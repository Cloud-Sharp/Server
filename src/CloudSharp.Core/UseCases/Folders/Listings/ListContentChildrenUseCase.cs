using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.UseCases.Folders.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Folders.Listings;

public sealed class ListContentChildrenUseCase : IUseCase<ListContentChildrenQuery, ContentChildrenPageDto>
{
    private IFolderReader? FolderReader { get; }
    private IContentChildrenReader? ChildrenReader { get; }

    public ListContentChildrenUseCase() { }

    public ListContentChildrenUseCase(
        IFolderReader folderReader,
        IContentChildrenReader childrenReader)
    {
        FolderReader = folderReader;
        ChildrenReader = childrenReader;
    }

    public async Task<Result<ContentChildrenPageDto>> ExecuteAsync(
        ListContentChildrenQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = new ListContentChildrenQueryValidator().Validate(query);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<ContentChildrenPageDto>();
        }

        if (FolderReader is null || ChildrenReader is null)
        {
            return Result.Fail<ContentChildrenPageDto>(CommonError.DependencyUnavailable());
        }

        long? parentFolderId = null;
        if (query.FolderPublicId is { } folderPublicId)
        {
            var readResult = await FolderReader.ReadAsync(query.Mount.MountId, folderPublicId, cancellationToken);
            if (readResult.IsFailed)
            {
                return Result.Fail<ContentChildrenPageDto>(readResult.Errors);
            }

            var visibleResult = FolderUseCaseSupport.RequireVisible(readResult.Value, query.Mount, folderPublicId);
            if (visibleResult.IsFailed)
            {
                return Result.Fail<ContentChildrenPageDto>(visibleResult.Errors);
            }

            var parent = visibleResult.Value.Folder;
            if (parent.Status != ContentLifecycleStatus.Active)
            {
                return Result.Fail<ContentChildrenPageDto>(FolderUseCaseSupport.InvalidStatus());
            }

            parentFolderId = parent.Id;
        }

        return await ChildrenReader.ReadAsync(
            query.Mount.MountId,
            parentFolderId,
            query.Cursor,
            query.Limit,
            query.Type,
            query.Sort,
            query.Descending,
            cancellationToken);
    }
}
