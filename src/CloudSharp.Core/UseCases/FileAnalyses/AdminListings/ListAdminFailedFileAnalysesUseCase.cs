using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.FileAnalyses.AdminListings;

public sealed class ListAdminFailedFileAnalysesUseCase
    : IUseCase<ListAdminFailedFileAnalysesQuery, AdminFileAnalysisPageDto>
{
    private IFailedFileAnalysisReader FailedAnalysisReader { get; } = null!;

    public ListAdminFailedFileAnalysesUseCase() { }

    internal ListAdminFailedFileAnalysesUseCase(IFailedFileAnalysisReader failedAnalysisReader) =>
        FailedAnalysisReader = failedAnalysisReader;
    public Task<Result<AdminFileAnalysisPageDto>> ExecuteAsync(
        ListAdminFailedFileAnalysesQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = new ListAdminFailedFileAnalysesQueryValidator().Validate(query);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<AdminFileAnalysisPageDto>());
        }

        throw new NotImplementedException();
    }
}
