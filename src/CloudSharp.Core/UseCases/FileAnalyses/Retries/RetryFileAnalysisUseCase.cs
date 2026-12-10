using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.FileAnalyses.Retries;

public sealed class RetryFileAnalysisUseCase : IUseCase<RetryFileAnalysisCommand, FileAnalysisDto>
{
    public Task<Result<FileAnalysisDto>> ExecuteAsync(
        RetryFileAnalysisCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new RetryFileAnalysisCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<FileAnalysisDto>());
        }

        throw new NotImplementedException();
    }
}
