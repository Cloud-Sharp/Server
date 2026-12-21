using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Workers.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Workers.Executions;

public sealed class ExecuteWorkerJobUseCase : IUseCase<ExecuteWorkerJobCommand, ExecuteWorkerJobResultDto>
{
    public Task<Result<ExecuteWorkerJobResultDto>> ExecuteAsync(
        ExecuteWorkerJobCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();

        var validation = new ExecuteWorkerJobCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<ExecuteWorkerJobResultDto>());
        }

        throw new NotImplementedException();
    }
}
