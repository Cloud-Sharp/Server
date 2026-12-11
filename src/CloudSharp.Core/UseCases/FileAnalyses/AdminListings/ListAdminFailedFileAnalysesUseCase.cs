using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Common.Errors;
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

    public async Task<Result<AdminFileAnalysisPageDto>> ExecuteAsync(
        ListAdminFailedFileAnalysesQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = new ListAdminFailedFileAnalysesQueryValidator().Validate(query);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<AdminFileAnalysisPageDto>();
        }

        if (FailedAnalysisReader is null)
        {
            return Result.Fail<AdminFileAnalysisPageDto>(CommonError.DependencyUnavailable());
        }

        var pageResult = await FailedAnalysisReader.ReadAdminPageAsync(
            query.AnalysisType,
            query.Cursor,
            query.Limit,
            cancellationToken);
        if (pageResult.IsFailed)
        {
            return Result.Fail<AdminFileAnalysisPageDto>(pageResult.Errors);
        }

        var page = pageResult.Value;
        var items = page.Items.Select(item => new AdminFileAnalysisDto(
            item.Analysis.AnalysisPublicId,
            item.Analysis.AnalysisType,
            item.Analysis.Status,
            item.Analysis.ErrorCode,
            item.Analysis.Attempt,
            item.Analysis.ExecutionSequence,
            item.Analysis.FilePublicId,
            item.Analysis.FileName,
            item.Analysis.CreatedAt,
            item.Analysis.CompletedAt,
            item.SpacePublicId,
            item.MountPublicId,
            item.Provider,
            item.ModelVersion)).ToArray();
        return Result.Ok(new AdminFileAnalysisPageDto(items, page.NextCursor));
    }
}
