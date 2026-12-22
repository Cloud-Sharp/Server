using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Domain.Workers;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases.Notifications;
using CloudSharp.Core.UseCases.Notifications.Projections;
using CloudSharp.Core.UseCases.Workers;
using CloudSharp.Core.UseCases.Workers.DeadLetterConfirmations;
using CloudSharp.Core.UseCases.Workers.Executions;
using CloudSharp.Core.UseCases.Workers.LeaseRenewals;
using CloudSharp.TestSupport.Fakes;
using FluentResults;
using NUnit.Framework;

namespace CloudSharp.Core.Tests.UseCases.Workers;

internal sealed record RecordedHandlerCall(
    JobContext Context, StreamEvent Message, CancellationToken Token, int TransactionId);

internal sealed class RecordingJobHandler : IJobHandler
{
    private readonly InvocationLog _log;
    private readonly IReadOnlySet<int> _supportedVersions;
    private readonly Queue<Func<JobContext, StreamEvent, CancellationToken, Task<Result<JobOutcome>>>> _outcomes = new();

    public RecordingJobHandler(
        InvocationLog log,
        string consumerGroup,
        string eventType,
        JobMode mode = JobMode.Leased,
        int contractVersion = 2,
        params int[] supportedVersions)
    {
        _log = log;
        ConsumerGroup = consumerGroup;
        EventType = eventType;
        Mode = mode;
        ContractVersion = contractVersion;
        _supportedVersions = (supportedVersions.Length == 0 ? [1] : supportedVersions).ToHashSet();
    }

    public string ConsumerGroup { get; }
    public string EventType { get; }
    public IReadOnlySet<int> SupportedVersions
    {
        get
        {
            _log.Record("handler.supported-versions");
            return _supportedVersions;
        }
    }

    public JobMode Mode { get; }
    public int ContractVersion { get; }
    public List<RecordedHandlerCall> Calls { get; } = [];
    public TaskCompletionSource<JobContext> CallStarted { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void EnqueueOutcome(JobOutcome outcome) =>
        _outcomes.Enqueue((_, _, _) => Task.FromResult(Result.Ok(outcome)));

    public void EnqueueResult(Result<JobOutcome> result) =>
        _outcomes.Enqueue((_, _, _) => Task.FromResult(result));

    public void EnqueueException(Exception exception) =>
        _outcomes.Enqueue((_, _, _) => Task.FromException<Result<JobOutcome>>(exception));

    public void Enqueue(Func<JobContext, StreamEvent, CancellationToken, Task<Result<JobOutcome>>> behavior) =>
        _outcomes.Enqueue(behavior);

    public Task<Result<JobOutcome>> HandleAsync(
        JobContext context, StreamEvent message, CancellationToken cancellationToken = default)
    {
        var transactionId = _log.CurrentTransactionId;
        _log.Record("handler.handle");
        Calls.Add(new(context, message, cancellationToken, transactionId));
        CallStarted.TrySetResult(context);
        if (_outcomes.Count > 0)
        {
            return _outcomes.Dequeue()(context, message, cancellationToken);
        }

        return Task.FromResult(Result.Ok<JobOutcome>(new JobOutcome.Succeeded()));
    }
}

internal sealed record RecordedLookup(string ConsumerGroup, string EventType, int TransactionId);

internal sealed class RecordingJobHandlerLookup(InvocationLog log) : IJobHandlerLookup
{
    private readonly Dictionary<(string ConsumerGroup, string EventType), IJobHandler> _handlers = new();

    public List<RecordedLookup> Lookups { get; } = [];

    public void Register(IJobHandler handler)
    {
        _handlers[(handler.ConsumerGroup, handler.EventType)] = handler;
    }

    public void Clear() => _handlers.Clear();

    public IJobHandler? Find(string consumerGroup, string eventType)
    {
        var transactionId = log.CurrentTransactionId;
        log.Record("handlers.find");
        Lookups.Add(new(consumerGroup, eventType, transactionId));
        return _handlers.GetValueOrDefault((consumerGroup, eventType));
    }
}

internal sealed record RecordedHeartbeatStart(JobLease Lease, CancellationToken Token, int TransactionId);

internal sealed class RecordingJobHeartbeat(InvocationLog log) : IJobHeartbeat
{
    private readonly InvocationLog _log = log;

    public List<RecordedHeartbeatStart> Starts { get; } = [];
    public List<RecordingJobHeartbeatRun> Runs { get; } = [];
    public bool HoldPendingRenewalOnStop { get; set; }
    public TaskCompletionSource<RecordingJobHeartbeatRun> RunStarted { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    public RecordingJobHeartbeatRun? CurrentRun => Runs.LastOrDefault();

    public Task<IJobHeartbeatRun> StartAsync(
        JobLease lease, JobDelivery delivery, CancellationToken cancellationToken = default)
    {
        var transactionId = _log.CurrentTransactionId;
        _log.Record("heartbeat.start");
        Starts.Add(new(lease, cancellationToken, transactionId));
        var run = new RecordingJobHeartbeatRun(_log, HoldPendingRenewalOnStop);
        Runs.Add(run);
        if (cancellationToken.CanBeCanceled)
        {
            cancellationToken.Register(run.CancelFromHost);
        }

        RunStarted.TrySetResult(run);
        return Task.FromResult<IJobHeartbeatRun>(run);
    }

    public void LoseLease() => CurrentRun?.LoseLease();
    public void FailRenewal() => CurrentRun?.FailRenewal();
}

internal sealed class RecordingJobHeartbeatRun : IJobHeartbeatRun
{
    private readonly InvocationLog _log;
    private readonly CancellationTokenSource _cancellation = new();
    private JobHeartbeatOutcome _outcome = JobHeartbeatOutcome.Stopped;

    public RecordingJobHeartbeatRun(InvocationLog log, bool holdPendingRenewal)
    {
        _log = log;
        CancellationToken = _cancellation.Token;
        if (holdPendingRenewal)
        {
            PendingRenewalCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public CancellationToken CancellationToken { get; }
    public TaskCompletionSource? PendingRenewalCompletion { get; }
    public TaskCompletionSource StopStarted { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int StopCallCount { get; private set; }
    public int StopSucceededCount { get; private set; }
    public bool NewRenewalsStopped { get; private set; }
    public JobHeartbeatOutcome Outcome => _outcome;

    public void LoseLease()
    {
        _outcome = JobHeartbeatOutcome.LeaseLost;
        _cancellation.Cancel();
    }

    public void FailRenewal()
    {
        _outcome = JobHeartbeatOutcome.RenewalFailed;
        _cancellation.Cancel();
    }

    public void CancelFromHost() => _cancellation.Cancel();

    public void CompletePendingRenewal() => PendingRenewalCompletion?.TrySetResult();

    public async Task<JobHeartbeatOutcome> StopAsync()
    {
        StopCallCount++;
        NewRenewalsStopped = true;
        _log.Record("heartbeat.stop");
        StopStarted.TrySetResult();
        if (PendingRenewalCompletion is not null)
        {
            _log.Record("heartbeat.pending-renewal-wait");
            await PendingRenewalCompletion.Task.ConfigureAwait(false);
            _log.Record("heartbeat.pending-renewal-finished");
        }

        StopSucceededCount++;
        return _outcome;
    }
}

internal sealed record RecordedStageCall(
    StreamEvent Source, NotificationPlan Plan, DateTimeOffset Now, CancellationToken Token, int TransactionId);

internal sealed class RecordingNotificationStore(InvocationLog log) : INotificationStore
{
    public List<RecordedStageCall> StageCalls { get; } = [];
    public List<(long UserId, long Position, DateTimeOffset Now, CancellationToken Token)> ContainsCalls { get; } = [];
    public List<(long UserId, long Position, DateTimeOffset Now, int Limit, CancellationToken Token)> ReadAfterCalls { get; } = [];
    public Queue<IError> StageFailures { get; } = new();
    public Func<int, IError?>? StageFailureFactory { get; set; }

    public Task<Result<bool>> ContainsAsync(
        long userId, long position, DateTimeOffset now, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        log.Record("notification-store.contains");
        ContainsCalls.Add(new(userId, position, now, cancellationToken));
        return Task.FromResult(Result.Ok(false));
    }

    public Task<Result> StageAsync(
        StreamEvent source, NotificationPlan plan, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var transactionId = log.CurrentTransactionId;
        log.Record("notification-store.stage");
        StageCalls.Add(new(source, plan, now, cancellationToken, transactionId));
        cancellationToken.ThrowIfCancellationRequested();
        var failure = StageFailureFactory?.Invoke(StageCalls.Count)
            ?? (StageFailures.Count > 0 ? StageFailures.Dequeue() : null);
        return Task.FromResult(failure is null ? Result.Ok() : Result.Fail(failure));
    }

    public Task<Result<IReadOnlyList<InboxItem>>> ReadAfterAsync(
        long userId, long position, DateTimeOffset now, int limit, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        log.Record("notification-store.read-after");
        ReadAfterCalls.Add(new(userId, position, now, limit, cancellationToken));
        return Task.FromResult(Result.Ok<IReadOnlyList<InboxItem>>([]));
    }
}

internal sealed class WorkerJobTestHarness
{
    public InvocationLog Log { get; } = new();
    public RecordingJobExecutionRepository Repository { get; }
    public RecordingTransactionExecutor Transactions { get; }
    public RecordingUnitOfWork UnitOfWork { get; }
    public RecordingJobHandlerLookup Handlers { get; }
    public RecordingJobHeartbeat Heartbeat { get; }
    public RecordingNotificationStore NotificationStore { get; }
    public FakeClock Clock { get; } = new(WorkerJobTestData.Now);
    public WorkerJobSettings Settings { get; } = WorkerJobTestData.Settings();
    public ExecuteWorkerJobUseCase ExecuteWorkerJob { get; }
    public ProjectNotificationsUseCase ProjectNotifications { get; }
    public RenewJobLeaseUseCase RenewJobLease { get; }
    public ConfirmJobDeadLetterUseCase ConfirmJobDeadLetter { get; }

    public WorkerJobTestHarness()
    {
        Repository = new RecordingJobExecutionRepository(Log);
        Transactions = new RecordingTransactionExecutor(Log);
        UnitOfWork = new RecordingUnitOfWork(Log);
        Handlers = new RecordingJobHandlerLookup(Log);
        Heartbeat = new RecordingJobHeartbeat(Log);
        NotificationStore = new RecordingNotificationStore(Log);
        ExecuteWorkerJob = new ExecuteWorkerJobUseCase(
            Repository, Transactions, UnitOfWork, Handlers, Heartbeat, Clock, Settings);
        ProjectNotifications = new ProjectNotificationsUseCase(NotificationStore, Clock);
        RenewJobLease = new RenewJobLeaseUseCase(Repository, Transactions);
        ConfirmJobDeadLetter = new ConfirmJobDeadLetterUseCase(Repository, Transactions);
    }

    public RecordingJobHandler RegisterTrashHandler(
        JobMode mode = JobMode.Leased, int contractVersion = 2, params int[] supportedVersions)
    {
        var handler = new RecordingJobHandler(Log, WorkerJobTestData.TrashGroup,
            WorkerJobTestData.TrashEventType, mode, contractVersion, supportedVersions);
        Handlers.Register(handler);
        return handler;
    }

    public RecordingJobHandler RegisterNotificationHandler(
        JobMode mode = JobMode.Transactional, int contractVersion = 2, params int[] supportedVersions)
    {
        var handler = new RecordingJobHandler(Log, WorkerJobTestData.NotificationGroup,
            WorkerJobTestData.NotificationEventType, mode, contractVersion, supportedVersions);
        Handlers.Register(handler);
        return handler;
    }

    public void AssertNoDependencyCalls()
    {
        Assert.That(Log.Entries, Is.Empty);
        Assert.That(Repository.ReadCalls, Is.Empty);
        Assert.That(Repository.LockReadCalls, Is.Empty);
        Assert.That(Repository.StageCalls, Is.Empty);
        Assert.That(Repository.AcquireCalls, Is.Empty);
        Assert.That(Repository.RenewCalls, Is.Empty);
        Assert.That(Repository.FinishCalls, Is.Empty);
        Assert.That(Repository.ConfirmCalls, Is.Empty);
        Assert.That(Heartbeat.Starts, Is.Empty);
        Assert.That(NotificationStore.StageCalls, Is.Empty);
        Assert.That(UnitOfWork.SaveChangesCallCount, Is.Zero);
        Assert.That(Transactions.TransactionCount, Is.Zero);
    }
}
