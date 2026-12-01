using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Contents.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Contents.Searches;

public sealed class SearchSpaceContentUseCase : IUseCase<SearchSpaceContentQuery, ContentSearchPageDto>
{
    private ISpaceAuthorizationReader? AuthorizationReader { get; }
    private IMountListCandidateReader? CandidateReader { get; }
    private IContentSearchReader? SearchReader { get; }
    private IFolderAncestryBatchReader? AncestryReader { get; }
    private IFileAnnotationReader? AnnotationReader { get; }
    private IMalwareScanPolicyReader? ScanPolicyReader { get; }

    public SearchSpaceContentUseCase() { }

    internal SearchSpaceContentUseCase(
        ISpaceAuthorizationReader authorizationReader,
        IMountListCandidateReader candidateReader,
        IContentSearchReader searchReader,
        IFolderAncestryBatchReader ancestryReader,
        IFileAnnotationReader annotationReader,
        IMalwareScanPolicyReader scanPolicyReader)
    {
        AuthorizationReader = authorizationReader;
        CandidateReader = candidateReader;
        SearchReader = searchReader;
        AncestryReader = ancestryReader;
        AnnotationReader = annotationReader;
        ScanPolicyReader = scanPolicyReader;
    }

    public async Task<Result<ContentSearchPageDto>> ExecuteAsync(
        SearchSpaceContentQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = await new SearchSpaceContentQueryValidator().ValidateAsync(query, cancellationToken);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<ContentSearchPageDto>();
        }

        throw new NotImplementedException();
    }
}
