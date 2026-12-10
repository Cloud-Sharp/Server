using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.FileAnalyses.FailedListings;

public sealed class ListFailedFileAnalysesUseCase : IUseCase<ListFailedFileAnalysesQuery, FileAnalysisPageDto>
{
    private IFailedFileAnalysisReader FailedAnalysisReader { get; } = null!;

    public ListFailedFileAnalysesUseCase() { }

    internal ListFailedFileAnalysesUseCase(IFailedFileAnalysisReader failedAnalysisReader) =>
        FailedAnalysisReader = failedAnalysisReader;
    public Task<Result<FileAnalysisPageDto>> ExecuteAsync(
        ListFailedFileAnalysesQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = new ListFailedFileAnalysesQueryValidator().Validate(query);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<FileAnalysisPageDto>());
        }

        throw new NotImplementedException();
    }
}
