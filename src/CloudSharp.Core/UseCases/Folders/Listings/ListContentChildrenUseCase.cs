using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Folders.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Folders.Listings;

public sealed class ListContentChildrenUseCase : IUseCase<ListContentChildrenQuery, ContentChildrenPageDto>
{
    private IFolderReader? FolderReader { get; }
    private IContentChildrenReader? ChildrenReader { get; }

    public ListContentChildrenUseCase() { }

    internal ListContentChildrenUseCase(
        IFolderReader folderReader,
        IContentChildrenReader childrenReader)
    {
        FolderReader = folderReader;
        ChildrenReader = childrenReader;
    }

    public Task<Result<ContentChildrenPageDto>> ExecuteAsync(
        ListContentChildrenQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = new ListContentChildrenQueryValidator().Validate(query);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<ContentChildrenPageDto>());
        }

        return Task.FromException<Result<ContentChildrenPageDto>>(new NotImplementedException());
    }
}
