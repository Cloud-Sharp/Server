using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Domain.Memberships;
using CloudSharp.Core.UseCases.Contents.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Contents.Searches;

public sealed class SearchMountContentUseCase : IUseCase<SearchMountContentQuery, ContentSearchPageDto>
{
    private ContentSearchPageReader? PageReader { get; }

    public SearchMountContentUseCase() { }

    public SearchMountContentUseCase(
        IContentSearchReader searchReader,
        IFolderAncestryBatchReader ancestryReader,
        IFileAnnotationReader annotationReader,
        IMalwareScanPolicyReader scanPolicyReader)
    {
        PageReader = new ContentSearchPageReader(searchReader, ancestryReader, annotationReader, scanPolicyReader);
    }

    public async Task<Result<ContentSearchPageDto>> ExecuteAsync(
        SearchMountContentQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = await new SearchMountContentQueryValidator().ValidateAsync(query, cancellationToken);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<ContentSearchPageDto>();
        }

        var mount = query.Mount;
        if (!mount.EffectivePermissions.Contains(SpacePermission.FilesRead))
        {
            return Result.Fail<ContentSearchPageDto>(CommonError.ResourceNotFound());
        }

        if (PageReader is null)
        {
            return Result.Fail<ContentSearchPageDto>(CommonError.DependencyUnavailable());
        }

        return await PageReader.ReadAsync(
            mount.Space.SpaceId,
            new Dictionary<long, Guid> { [mount.MountId] = mount.MountPublicId },
            query.Criteria,
            query.Cursor,
            query.Limit,
            cancellationToken);
    }
}
