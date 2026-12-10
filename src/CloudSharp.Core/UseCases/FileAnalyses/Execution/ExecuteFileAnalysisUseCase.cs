using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.FileAnalyses.Execution;

public sealed class ExecuteFileAnalysisUseCase : IUseCase<ExecuteFileAnalysisCommand, ExecuteFileAnalysisResultDto>
{
    public Task<Result<ExecuteFileAnalysisResultDto>> ExecuteAsync(
        ExecuteFileAnalysisCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new ExecuteFileAnalysisCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<ExecuteFileAnalysisResultDto>());
        }

        throw new NotImplementedException();
    }
}
