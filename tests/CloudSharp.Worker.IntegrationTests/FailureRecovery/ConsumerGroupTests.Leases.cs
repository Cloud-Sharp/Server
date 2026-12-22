using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases;
using CloudSharp.Core.UseCases.Workers.Dtos;
using CloudSharp.Core.UseCases.Workers.Executions;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using StackExchange.Redis;

namespace CloudSharp.Worker.IntegrationTests;

public sealed partial class ConsumerGroupTests
{
    [Test]
    public async Task ConsumeAsync_ShouldIsolateAQuarantineFromAnotherSubscriptionToTheSameDelivery()
    {
        var handler = new TestHandler
        {
            Run = (_, _) => Task.FromResult<JobOutcome>(new JobOutcome.Failed(ErrorCodes.Trash.InvalidState)),
        };
        using var host = CreateHost(handler, services =>
            services.AddScoped<IUseCase<ExecuteWorkerJobCommand, ExecuteWorkerJobResultDto>, TestSubscription>());
        var message = Trash();
        var id = await SendAsync(message);
        await SendAsync(message);
        await Task.WhenAll(Runner(host).ConsumeAsync(default), Runner(host, Consumers.Notification).ConsumeAsync(default));
        var failed = (await JobAsync(host, message.EventId))!;
        var succeeded = (await JobAsync(host, message.EventId, Consumers.Notification))!;
        Assert.That(failed.Status, Is.EqualTo(WorkerExecutionStatus.Dead));
        Assert.That(succeeded.Status, Is.EqualTo(WorkerExecutionStatus.Succeeded));
        Assert.That(failed.SourceStreamId, Is.EqualTo(id.ToString()));
        Assert.That(succeeded.SourceStreamId, Is.EqualTo(failed.SourceStreamId));
        Assert.That(failed.JobId, Is.Not.EqualTo(succeeded.JobId));
        Assert.That(await PendingAsync(), Is.Zero);
        Assert.That(await PendingAsync(Consumers.Notification), Is.Zero);
        Assert.That(await Redis.StreamLengthAsync(Dlq), Is.EqualTo(1));
    }

    // 테스트 구독은 같은 Stream ID와 EventId를 보존하고 알림 그룹에서만 알림 계약으로 변환한다.
    private sealed class TestSubscription(ExecuteWorkerJobUseCase execute)
        : IUseCase<ExecuteWorkerJobCommand, ExecuteWorkerJobResultDto>
    {
        public Task<Result<ExecuteWorkerJobResultDto>> ExecuteAsync(
            ExecuteWorkerJobCommand input, CancellationToken cancellationToken = default)
        {
            if (input.ConsumerGroup == Consumers.Notification && input.Message is { } original)
            {
                var notice = Notification() with { EventId = original.EventId, AggregatePublicId = original.AggregatePublicId };
                input = input with { EventType = notice.EventType, Message = notice };
            }
            return execute.ExecuteAsync(input, cancellationToken);
        }
    }

    [Test]
    public async Task Host_ShouldRenewLeaseAndPendingWhileOnlyTheBusyGroupWaits()
    {
        var first = Trash();
        var next = Trash();
        var notice = Notification();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var host = CreateHost(new TestHandler
        {
            Run = async (context, token) =>
            {
                if (context.SourceEventId == first.EventId)
                {
                    started.TrySetResult();
                    await release.Task.WaitAsync(token);
                }
                return new JobOutcome.Succeeded();
            },
        });
        await SendAsync(first);
        await SendAsync(next);
        await SendAsync(notice);
        await host.StartAsync();
        try
        {
            await started.Task.WaitAsync(Timeout);
            await UntilAsync(async () => (await JobAsync(host, notice.EventId, Consumers.Notification))?.Status
                == WorkerExecutionStatus.Succeeded && await PendingAsync(Consumers.Notification) == 0);
            await UntilAsync(async () =>
            {
                var job = (await JobAsync(host, first.EventId))!;
                return (job.HeartbeatAt - job.StartedAt).TotalSeconds > 1.3;
            });
            var current = (await JobAsync(host, first.EventId))!;
            Assert.That(current.LeaseExpiresAt - current.HeartbeatAt, Is.EqualTo(TimeSpan.FromSeconds(1)));
            Assert.That(current.Attempt, Is.EqualTo(1));
            Assert.That(await JobAsync(host, next.EventId), Is.Null);
            var pel = await Redis.StreamPendingMessagesAsync(Stream, Consumers.Trash, 3, RedisValue.Null);
            Assert.That(pel[0].IdleTimeInMilliseconds, Is.LessThan(1000));
            Assert.That(pel[0].DeliveryCount, Is.EqualTo(1));
            release.TrySetResult();
            await UntilAsync(async () => await PendingAsync() == 0);
            Assert.That((await JobAsync(host, next.EventId))?.Status, Is.EqualTo(WorkerExecutionStatus.Succeeded));
            Assert.That((await JobAsync(host, first.EventId))!.LeaseExpiresAt, Is.Null);
        }
        finally
        {
            release.TrySetResult();
            await host.StopAsync();
        }
    }

    [Test]
    public async Task ConsumeAsync_ShouldHoldDeferredDuplicatesAndTakeOverWithSameJobAfterExpiry()
    {
        var message = Trash();
        var next = Trash();
        var calls = new List<JobContext>();
        var handler = new TestHandler
        {
            Run = (context, _) =>
            {
                calls.Add(context);
                return Task.FromResult<JobOutcome>(calls.Count == 1
                    ? new JobOutcome.Deferred() : new JobOutcome.Succeeded());
            },
        };
        using var host = CreateHost(handler);
        var runner = Runner(host);
        await SendAsync(message);
        await SendAsync(message);
        await SendAsync(next);
        await runner.ConsumeAsync(default);
        Assert.That(calls.Select(x => x.SourceEventId), Is.EqualTo(new[] { message.EventId, next.EventId }));
        Assert.That(await PendingAsync(), Is.EqualTo(2));
        await UntilAsync(async () =>
        {
            await runner.ConsumeAsync(default);
            return await PendingAsync() == 0;
        });
        Assert.That(calls, Has.Count.EqualTo(3));
        Assert.That(calls[2].Attempt, Is.EqualTo(2));
        Assert.That(calls[2].JobId, Is.EqualTo(calls[0].JobId));
        Assert.That(calls[2].LeaseOwner, Is.Not.EqualTo(calls[0].LeaseOwner));
        Assert.That((await JobAsync(host, message.EventId))!.Status, Is.EqualTo(WorkerExecutionStatus.Succeeded));
    }

    [Test]
    public async Task ConsumeAsync_ShouldDiscardLateFailureAfterLeaseLoss()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var message = Trash();
        using var host = CreateHost(new TestHandler
        {
            Run = async (_, token) =>
            {
                started.TrySetResult();
                try { await Task.Delay(Timeout, token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                return new JobOutcome.Failed(ErrorCodes.Common.PreconditionFailed);
            },
        });
        await SendAsync(message);
        var consuming = Runner(host).ConsumeAsync(default);
        await started.Task.WaitAsync(Timeout);
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE worker_job_executions SET lease_expires_at = clock_timestamp(),
                    heartbeat_at = clock_timestamp() - interval '1 second' WHERE status = 'PROCESSING'
            """);
        await consuming.WaitAsync(TimeSpan.FromSeconds(4));
        Assert.That((await JobAsync(host, message.EventId))!.Status, Is.EqualTo(WorkerExecutionStatus.Processing));
        Assert.That(await PendingAsync(), Is.EqualTo(1));
        Assert.That(await Redis.StreamLengthAsync(Dlq), Is.Zero);
    }

    [Test]
    public async Task ConsumeAsync_ShouldLeaveTransientHandlerConnectionFailurePending()
    {
        using var host = CreateHost(new TestHandler
        {
            Run = (_, _) => throw new RedisConnectionException(ConnectionFailureType.SocketFailure, "interrupted"),
        });
        var message = Trash();
        await SendAsync(message);
        Assert.ThrowsAsync<InvalidOperationException>(() => Runner(host).ConsumeAsync(default));
        Assert.That((await JobAsync(host, message.EventId))!.Status, Is.EqualTo(WorkerExecutionStatus.Processing));
        Assert.That(await PendingAsync(), Is.EqualTo(1));
        Assert.That(await Redis.StreamLengthAsync(Dlq), Is.Zero);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task StopAsync_ShouldDrainOnlyActiveItemAndRecoverTheRestOnRestart(bool finishWithinGrace)
    {
        var message = Trash();
        var next = Trash();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var host = CreateHost(new TestHandler
        {
            Run = async (_, token) =>
            {
                started.TrySetResult();
                await finish.Task.WaitAsync(token);
                return new JobOutcome.Succeeded();
            },
        });
        await SendAsync(message);
        await SendAsync(next);
        await host.StartAsync();
        await started.Task.WaitAsync(Timeout);
        var stopped = host.StopAsync();
        if (finishWithinGrace) finish.TrySetResult();
        await stopped.WaitAsync(Timeout);
        var previous = (await JobAsync(host, message.EventId))!;
        Assert.That(previous.Status, Is.EqualTo(finishWithinGrace
            ? WorkerExecutionStatus.Succeeded : WorkerExecutionStatus.Processing));
        Assert.That(await JobAsync(host, next.EventId), Is.Null);
        Assert.That(await PendingAsync(), Is.EqualTo(finishWithinGrace ? 1 : 2));

        using var restarted = CreateHost();
        var runner = Runner(restarted);
        await UntilAsync(async () =>
        {
            await runner.ConsumeAsync(default);
            return await PendingAsync() == 0;
        });
        var recovered = (await JobAsync(restarted, message.EventId))!;
        Assert.That(recovered.Status, Is.EqualTo(WorkerExecutionStatus.Succeeded));
        Assert.That(recovered.JobId, Is.EqualTo(previous.JobId));
        Assert.That(recovered.Attempt, Is.EqualTo(finishWithinGrace ? 1 : 2));
        Assert.That((await JobAsync(restarted, next.EventId))?.Status, Is.EqualTo(WorkerExecutionStatus.Succeeded));
    }
}
