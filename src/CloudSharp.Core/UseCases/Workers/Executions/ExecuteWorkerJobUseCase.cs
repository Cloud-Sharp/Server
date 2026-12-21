using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.UseCases.Workers.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Workers.Executions;

public sealed class ExecuteWorkerJobUseCase : IUseCase<ExecuteWorkerJobCommand, ExecuteWorkerJobResultDto>
{
    private IJobExecutionRepository JobExecutions { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private IJobHandlerLookup Handlers { get; } = null!;
    private IJobHeartbeat Heartbeat { get; } = null!;
    private IClock Clock { get; } = null!;
    private WorkerJobSettings Settings { get; } = null!;

    public ExecuteWorkerJobUseCase() { }

    internal ExecuteWorkerJobUseCase(
        IJobExecutionRepository jobExecutions,
        ITransactionExecutor transactionExecutor,
        IUnitOfWork unitOfWork,
        IJobHandlerLookup handlers,
        IJobHeartbeat heartbeat,
        IClock clock,
        WorkerJobSettings settings)
    {
        JobExecutions = jobExecutions;
        TransactionExecutor = transactionExecutor;
        UnitOfWork = unitOfWork;
        Handlers = handlers;
        Heartbeat = heartbeat;
        Clock = clock;
        Settings = settings;
    }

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
