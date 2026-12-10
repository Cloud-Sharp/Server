using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.FileAnalyses.Recoveries;

public sealed class RecoverFileAnalysesUseCase : IUseCase<RecoverFileAnalysesCommand, RecoverFileAnalysesResultDto>
{
    public Task<Result<RecoverFileAnalysesResultDto>> ExecuteAsync(
        RecoverFileAnalysesCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new RecoverFileAnalysesCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<RecoverFileAnalysesResultDto>());
        }

        throw new NotImplementedException();
    }
}
