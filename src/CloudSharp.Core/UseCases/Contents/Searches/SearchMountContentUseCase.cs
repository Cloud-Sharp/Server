using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Contents.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Contents.Searches;

public sealed class SearchMountContentUseCase : IUseCase<SearchMountContentQuery, ContentSearchPageDto>
{
    private IContentSearchReader? SearchReader { get; }
    private IFolderAncestryBatchReader? AncestryReader { get; }
    private IFileAnnotationReader? AnnotationReader { get; }
    private IMalwareScanPolicyReader? ScanPolicyReader { get; }

    public SearchMountContentUseCase() { }

    internal SearchMountContentUseCase(
        IContentSearchReader searchReader,
        IFolderAncestryBatchReader ancestryReader,
        IFileAnnotationReader annotationReader,
        IMalwareScanPolicyReader scanPolicyReader)
    {
        SearchReader = searchReader;
        AncestryReader = ancestryReader;
        AnnotationReader = annotationReader;
        ScanPolicyReader = scanPolicyReader;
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

        throw new NotImplementedException();
    }
}
