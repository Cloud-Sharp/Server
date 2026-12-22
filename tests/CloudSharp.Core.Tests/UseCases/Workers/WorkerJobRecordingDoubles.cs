using System.Data;
using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Domain.Workers;
using FluentResults;

namespace CloudSharp.Core.Tests.UseCases.Workers;

internal sealed class InvocationLog
{
    private readonly List<string> _entries = [];
    private int _nextTransactionId;
    private int _currentTransactionId;

    public IReadOnlyList<string> Entries => _entries;
    public int CurrentTransactionId => _currentTransactionId;

    public int BeginTransaction()
    {
        if (_currentTransactionId != 0)
        {
            throw new InvalidOperationException("Nested transactions are not supported.");
        }

        var id = ++_nextTransactionId;
        _entries.Add($"transaction.begin:{id}");
        _currentTransactionId = id;
        return id;
    }

    public void CommitTransaction(int id)
    {
        _entries.Add($"transaction.commit:{id}");
        CompleteTransaction(id);
    }

    public void FailCommitTransaction(int id)
    {
        _entries.Add($"transaction.commit-failed:{id}");
        CompleteTransaction(id);
    }

    public void RollbackTransaction(int id)
    {
        _entries.Add($"transaction.rollback:{id}");
        CompleteTransaction(id);
    }

    public void Record(string name) =>
        _entries.Add(_currentTransactionId == 0 ? name : $"tx{_currentTransactionId}:{name}");

    private void CompleteTransaction(int id)
    {
        if (_currentTransactionId != id)
        {
            throw new InvalidOperationException($"Transaction {id} is not active.");
        }

        _currentTransactionId = 0;
    }
}

internal sealed class RecordingTransactionExecutor(InvocationLog log) : ITransactionExecutor
{
    public int CommitCount { get; private set; }
    public int CommitFailureCount { get; private set; }
    public int RollbackCount { get; private set; }
    public int TransactionCount => CommitCount + CommitFailureCount + RollbackCount;
    public Func<int, IError?>? CommitFailureFactory { get; set; }
    public Action<int>? AfterCommit { get; set; }

    public async Task<Result> ExecuteAsync(
        Func<CancellationToken, Task<Result>> operation,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        cancellationToken.ThrowIfCancellationRequested();
        var id = log.BeginTransaction();
        try
        {
            var result = await operation(cancellationToken).ConfigureAwait(false);
            if (result.IsFailed)
            {
                log.RollbackTransaction(id);
                RollbackCount++;
                return result;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (CommitFailureFactory?.Invoke(id) is { } failure)
            {
                log.FailCommitTransaction(id);
                CommitFailureCount++;
                return Result.Fail(failure);
            }

            log.CommitTransaction(id);
            CommitCount++;
            AfterCommit?.Invoke(id);
            return result;
        }
        catch
        {
            if (log.CurrentTransactionId == id)
            {
                log.RollbackTransaction(id);
                RollbackCount++;
            }

            throw;
        }
    }

    public async Task<Result<T>> ExecuteAsync<T>(
        Func<CancellationToken, Task<Result<T>>> operation,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        cancellationToken.ThrowIfCancellationRequested();
        var id = log.BeginTransaction();
        try
        {
            var result = await operation(cancellationToken).ConfigureAwait(false);
            if (result.IsFailed)
            {
                log.RollbackTransaction(id);
                RollbackCount++;
                return result;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (CommitFailureFactory?.Invoke(id) is { } failure)
            {
                log.FailCommitTransaction(id);
                CommitFailureCount++;
                return Result.Fail<T>(failure);
            }

            log.CommitTransaction(id);
            CommitCount++;
            AfterCommit?.Invoke(id);
            return result;
        }
        catch
        {
            if (log.CurrentTransactionId == id)
            {
                log.RollbackTransaction(id);
                RollbackCount++;
            }

            throw;
        }
    }
}

internal sealed class RecordingUnitOfWork(InvocationLog log) : IUnitOfWork
{
    public List<CancellationToken> Tokens { get; } = [];
    public Queue<IError> SaveFailures { get; } = new();
    public Func<int, IError?>? SaveChangesFailureFactory { get; set; }
    public Exception? ExceptionToThrow { get; set; }
    public int SaveChangesCallCount => Tokens.Count;

    public Task<Result<int>> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        log.Record("unit-of-work.save");
        Tokens.Add(cancellationToken);
        if (ExceptionToThrow is not null)
        {
            throw ExceptionToThrow;
        }

        var failure = SaveChangesFailureFactory?.Invoke(SaveChangesCallCount)
            ?? (SaveFailures.Count > 0 ? SaveFailures.Dequeue() : null);
        return Task.FromResult(failure is null ? Result.Ok(0) : Result.Fail<int>(failure));
    }
}

internal sealed record RecordedRead(JobExecutionKey Key, CancellationToken Token, int TransactionId);
internal sealed record RecordedStage(WorkerJobExecution Execution, CancellationToken Token, int TransactionId);
internal sealed record RecordedAcquire(JobClaim Claim, CancellationToken Token, int TransactionId);
internal sealed record RecordedRenew(JobLease Lease, CancellationToken Token, int TransactionId);
internal sealed record RecordedFinish(JobCompletion Completion, CancellationToken Token, int TransactionId);
internal sealed record RecordedConfirm(JobDeadConfirmation Confirmation, CancellationToken Token, int TransactionId);

internal sealed class RecordingJobExecutionRepository(InvocationLog log) : IJobExecutionRepository
{
    private readonly Queue<Func<Result<JobExecutionRead>>> _readResponses = new();
    private readonly Queue<Func<Result<JobExecutionRead>>> _lockReadResponses = new();
    private readonly Queue<Func<JobClaim, Result<WorkerJobExecution?>>> _acquireResponses = new();
    private readonly Queue<Result<bool>> _renewResponses = new();
    private readonly Queue<Func<JobCompletion, Result<WorkerJobExecution?>>> _finishResponses = new();
    private readonly Queue<Result<bool>> _confirmResponses = new();
    private readonly Queue<IError> _stageFailures = new();

    public List<RecordedRead> ReadCalls { get; } = [];
    public List<RecordedRead> LockReadCalls { get; } = [];
    public List<RecordedStage> StageCalls { get; } = [];
    public List<RecordedAcquire> AcquireCalls { get; } = [];
    public List<RecordedRenew> RenewCalls { get; } = [];
    public List<RecordedFinish> FinishCalls { get; } = [];
    public List<RecordedConfirm> ConfirmCalls { get; } = [];
    public WorkerJobExecution? LastReadExecution { get; private set; }
    public Func<JobLease, CancellationToken, Task<Result<bool>>>? RenewHandler { get; set; }

    public void EnqueueRead(WorkerJobExecution? execution = null, DateTimeOffset? observedAt = null) =>
        _readResponses.Enqueue(() => WorkerJobTestData.ReadResponse(execution, observedAt));

    public void EnqueueRead(Func<WorkerJobExecution?> executionFactory, DateTimeOffset? observedAt = null) =>
        _readResponses.Enqueue(() => WorkerJobTestData.ReadResponse(executionFactory(), observedAt));

    public void EnqueueReadFailure(IError error) =>
        _readResponses.Enqueue(() => Result.Fail<JobExecutionRead>(error));

    public void EnqueueLockRead(WorkerJobExecution? execution = null, DateTimeOffset? observedAt = null) =>
        _lockReadResponses.Enqueue(() => WorkerJobTestData.ReadResponse(execution, observedAt));

    public void EnqueueLockRead(Func<WorkerJobExecution?> executionFactory, DateTimeOffset? observedAt = null) =>
        _lockReadResponses.Enqueue(() => WorkerJobTestData.ReadResponse(executionFactory(), observedAt));

    public void EnqueueLockReadFailure(IError error) =>
        _lockReadResponses.Enqueue(() => Result.Fail<JobExecutionRead>(error));

    public void EnqueueStageFailure(IError error) => _stageFailures.Enqueue(error);

    public void EnqueueAcquire(Func<JobClaim, WorkerJobExecution?> factory) =>
        _acquireResponses.Enqueue(claim =>
        {
            var execution = factory(claim);
            return Result.Ok(execution is null ? null : WorkerJobTestData.Copy(execution));
        });

    public void EnqueueAcquire(WorkerJobExecution? execution) => EnqueueAcquire(_ => execution);
    public void EnqueueAcquireNull() => EnqueueAcquire(_ => null);
    public void EnqueueAcquireFailure(IError error) =>
        _acquireResponses.Enqueue(_ => Result.Fail<WorkerJobExecution?>(error));

    public void EnqueueRenew(bool value) => _renewResponses.Enqueue(Result.Ok(value));
    public void EnqueueRenewFailure(IError error) => _renewResponses.Enqueue(Result.Fail<bool>(error));

    public void EnqueueFinish(Func<JobCompletion, WorkerJobExecution?> factory) =>
        _finishResponses.Enqueue(completion =>
        {
            var execution = factory(completion);
            return Result.Ok(execution is null ? null : WorkerJobTestData.Copy(execution));
        });

    public void EnqueueFinish(WorkerJobExecution? execution) => EnqueueFinish(_ => execution);
    public void EnqueueFinishNull() => EnqueueFinish(_ => null);
    public void EnqueueFinishFailure(IError error) =>
        _finishResponses.Enqueue(_ => Result.Fail<WorkerJobExecution?>(error));

    public void EnqueueConfirm(bool value) => _confirmResponses.Enqueue(Result.Ok(value));
    public void EnqueueConfirmFailure(IError error) => _confirmResponses.Enqueue(Result.Fail<bool>(error));

    public Task<Result<JobExecutionRead>> ReadAsync(
        JobExecutionKey key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var transactionId = log.CurrentTransactionId;
        log.Record("repo.read");
        ReadCalls.Add(new(key, cancellationToken, transactionId));
        var result = _readResponses.Count > 0
            ? _readResponses.Dequeue()()
            : WorkerJobTestData.ReadResponse(null, null);
        if (result.IsSuccess)
        {
            LastReadExecution = result.Value.Execution;
        }

        return Task.FromResult(result);
    }

    public Task<Result<JobExecutionRead>> LockAndReadAsync(
        JobExecutionKey key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var transactionId = log.CurrentTransactionId;
        log.Record("repo.lock-read");
        LockReadCalls.Add(new(key, cancellationToken, transactionId));
        var result = _lockReadResponses.Count > 0
            ? _lockReadResponses.Dequeue()()
            : WorkerJobTestData.ReadResponse(null, null);
        if (result.IsSuccess)
        {
            LastReadExecution = result.Value.Execution;
        }

        return Task.FromResult(result);
    }

    public Task<Result> StageOutcomeAsync(
        WorkerJobExecution execution, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var transactionId = log.CurrentTransactionId;
        log.Record("repo.stage-outcome");
        StageCalls.Add(new(WorkerJobTestData.Copy(execution), cancellationToken, transactionId));
        var failure = _stageFailures.Count > 0 ? _stageFailures.Dequeue() : null;
        return Task.FromResult(failure is null ? Result.Ok() : Result.Fail(failure));
    }

    public Task<Result<WorkerJobExecution?>> TryAcquireAsync(
        JobClaim claim, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var transactionId = log.CurrentTransactionId;
        log.Record(claim is JobClaim.Start ? "repo.acquire.start" : "repo.acquire.take-over");
        AcquireCalls.Add(new(claim, cancellationToken, transactionId));
        var result = _acquireResponses.Count > 0
            ? _acquireResponses.Dequeue()(claim)
            : Result.Ok<WorkerJobExecution?>(null);
        return Task.FromResult(result);
    }

    public Task<Result<bool>> TryRenewAsync(JobLease lease, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var transactionId = log.CurrentTransactionId;
        log.Record("repo.renew");
        RenewCalls.Add(new(lease, cancellationToken, transactionId));
        if (RenewHandler is not null)
        {
            return RenewHandler(lease, cancellationToken);
        }

        var result = _renewResponses.Count > 0 ? _renewResponses.Dequeue() : Result.Ok(true);
        return Task.FromResult(result);
    }

    public Task<Result<WorkerJobExecution?>> TryFinishAsync(
        JobCompletion completion, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var transactionId = log.CurrentTransactionId;
        log.Record("repo.finish");
        FinishCalls.Add(new(completion, cancellationToken, transactionId));
        var result = _finishResponses.Count > 0
            ? _finishResponses.Dequeue()(completion)
            : Result.Ok<WorkerJobExecution?>(null);
        return Task.FromResult(result);
    }

    public Task<Result<bool>> TryConfirmDeadAsync(
        JobDeadConfirmation confirmation, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var transactionId = log.CurrentTransactionId;
        log.Record("repo.confirm-dead");
        ConfirmCalls.Add(new(confirmation, cancellationToken, transactionId));
        var result = _confirmResponses.Count > 0 ? _confirmResponses.Dequeue() : Result.Ok(false);
        return Task.FromResult(result);
    }
}
