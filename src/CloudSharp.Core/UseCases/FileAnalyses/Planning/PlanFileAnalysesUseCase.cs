using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.FileAnalyses.Planning;

public sealed class PlanFileAnalysesUseCase : IUseCase<PlanFileAnalysesCommand, PlanFileAnalysesResultDto>
{
    public Task<Result<PlanFileAnalysesResultDto>> ExecuteAsync(
        PlanFileAnalysesCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new PlanFileAnalysesCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<PlanFileAnalysesResultDto>());
        }

        throw new NotImplementedException();
    }
}
