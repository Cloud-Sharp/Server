using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Common.Errors;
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

    public async Task<Result<FileAnalysisPageDto>> ExecuteAsync(
        ListFailedFileAnalysesQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = new ListFailedFileAnalysesQueryValidator().Validate(query);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<FileAnalysisPageDto>();
        }

        if (FailedAnalysisReader is null)
        {
            return Result.Fail<FileAnalysisPageDto>(CommonError.DependencyUnavailable());
        }

        var pageResult = await FailedAnalysisReader.ReadMountPageAsync(
            query.Mount.MountId,
            query.AnalysisType,
            query.Cursor,
            query.Limit,
            cancellationToken);
        if (pageResult.IsFailed)
        {
            return Result.Fail<FileAnalysisPageDto>(pageResult.Errors);
        }

        var page = pageResult.Value;
        var items = page.Items.Select(item => new FileAnalysisDto(
            item.AnalysisPublicId,
            item.AnalysisType,
            item.Status,
            item.ErrorCode,
            item.Attempt,
            item.ExecutionSequence,
            item.FilePublicId,
            item.FileName,
            item.CreatedAt,
            item.CompletedAt)).ToArray();
        return Result.Ok(new FileAnalysisPageDto(items, page.NextCursor));
    }
}
