using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.FileAnalyses.AdminRetries;

public sealed class RetryAdminFileAnalysisUseCase
    : IUseCase<RetryAdminFileAnalysisCommand, AdminFileAnalysisDto>
{
    public Task<Result<AdminFileAnalysisDto>> ExecuteAsync(
        RetryAdminFileAnalysisCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new RetryAdminFileAnalysisCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<AdminFileAnalysisDto>());
        }

        throw new NotImplementedException();
    }
}
