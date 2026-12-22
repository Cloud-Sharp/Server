using System.Text.Json;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases;
using CloudSharp.Core.UseCases.Workers.DeadLetterConfirmations;
using CloudSharp.Core.UseCases.Workers.Dtos;
using CloudSharp.Infrastructure.Messaging.RedisStreams;
using CloudSharp.Infrastructure.Persistence.Entities;
using FluentResults;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using StackExchange.Redis;

namespace CloudSharp.Worker.IntegrationTests;

public sealed partial class ConsumerGroupTests
{
    [Test]
    public async Task ConsumeAsync_ShouldHoldOnlyUnknownAndUnidentifiableEntriesAcrossReclaimAndNewReads()
    {
        using var host = CreateHost();
        var runner = Runner(host, Consumers.Notification);
        await Redis.StreamAddAsync(Stream, EventStreamCodec.Field, "{");
        await Redis.StreamAddAsync(Stream, EventStreamCodec.Field, "null");
        var unknown = Notification();
        await Redis.StreamAddAsync(Stream, EventStreamCodec.Field,
            EventStreamCodec.Encode(unknown).Replace("TreePurged", "FutureEvent"));
        var first = Notification();
        await SendAsync(first);
        Assert.That(await runner.ConsumeAsync(default), Is.EqualTo(4));
        Assert.That((await JobAsync(host, first.EventId, Consumers.Notification))?.Status,
            Is.EqualTo(WorkerExecutionStatus.Succeeded));
        Assert.That(await JobAsync(host, unknown.EventId, Consumers.Notification), Is.Null);
        await Task.Delay(180);
        var next = Notification();
        await SendAsync(next);
        Assert.That(await runner.ConsumeAsync(default), Is.EqualTo(4));
        Assert.That(await PendingAsync(Consumers.Notification), Is.EqualTo(3));
        Assert.That(await Redis.StreamLengthAsync(Dlq), Is.Zero);
        Assert.That((await JobAsync(host, next.EventId, Consumers.Notification))?.Status,
            Is.EqualTo(WorkerExecutionStatus.Succeeded));
        await Redis.StreamDeleteConsumerGroupAsync(Stream, Consumers.Notification);
        Assert.That(await runner.ConsumeAsync(default), Is.EqualTo(5));
        Assert.That(await PendingAsync(Consumers.Notification), Is.EqualTo(3));
    }

    [Test]
    public async Task ConsumeAsync_ShouldKeepFailureIdentityAcrossBothDeadLetterInterruptions()
    {
        var confirmation = new InterruptConfirmation();
        using var host = CreateHost(customize: services => services
            .AddScoped<IUseCase<ConfirmJobDeadLetterCommand, ConfirmJobDeadLetterResultDto>>(provider =>
                confirmation.WithInner(provider.GetRequiredService<ConfirmJobDeadLetterUseCase>())));
        var runner = Runner(host, Consumers.Notification);
        var message = Notification();
        var raw = EventStreamCodec.Encode(message).Replace("\"payload\":", "\"payload\":\"broken\",\"original\":");
        var streamId = await Redis.StreamAddAsync(Stream, EventStreamCodec.Field, raw);
        await Redis.StringSetAsync(Dlq, "wrong-type");
        var other = Notification();
        await SendAsync(other);
        Assert.ThrowsAsync<InvalidOperationException>(() => runner.ConsumeAsync(default));
        var failed = (await JobAsync(host, message.EventId, Consumers.Notification))!;
        Assert.That(failed.Status, Is.EqualTo(WorkerExecutionStatus.Failed));
        Assert.That(failed.LastErrorCode, Is.EqualTo(ErrorCodes.Job.SchemaUnsupported));
        Assert.That(await PendingAsync(Consumers.Notification), Is.EqualTo(1));
        Assert.That((await JobAsync(host, other.EventId, Consumers.Notification))?.Status,
            Is.EqualTo(WorkerExecutionStatus.Succeeded));

        await Redis.KeyDeleteAsync(Dlq);
        await Task.Delay(180);
        Assert.ThrowsAsync<InvalidOperationException>(() => runner.ConsumeAsync(default));
        Assert.That(await Redis.StreamLengthAsync(Dlq), Is.EqualTo(1));
        Assert.That(await PendingAsync(Consumers.Notification), Is.EqualTo(1));
        await Task.Delay(180);
        await runner.ConsumeAsync(default);
        var final = (await JobAsync(host, message.EventId, Consumers.Notification))!;
        Assert.That(final.Status, Is.EqualTo(WorkerExecutionStatus.Dead));
        Assert.That(final.FailureId, Is.EqualTo(failed.FailureId));
        Assert.That(final.JobId, Is.EqualTo(failed.JobId));
        Assert.That(await PendingAsync(Consumers.Notification), Is.Zero);
        var copies = await Redis.StreamRangeAsync(Dlq);
        Assert.That(copies, Has.Length.EqualTo(2));
        foreach (var copy in copies)
        {
            using var doc = JsonDocument.Parse(copy["failure"].ToString());
            var body = doc.RootElement;
            Assert.That(body.GetProperty("failureId").GetGuid(), Is.EqualTo(failed.FailureId));
            Assert.That(body.GetProperty("sourceStreamId").GetString(), Is.EqualTo(streamId.ToString()));
            Assert.That(body.GetProperty("event").GetProperty("payload").GetString(), Is.EqualTo("broken"));
            Assert.That(body.GetProperty("errorCode").GetString(), Is.EqualTo(failed.LastErrorCode));
        }
    }

    private sealed class InterruptConfirmation : IUseCase<ConfirmJobDeadLetterCommand, ConfirmJobDeadLetterResultDto>
    {
        private ConfirmJobDeadLetterUseCase _inner = null!;
        private bool _interrupted;
        public InterruptConfirmation WithInner(ConfirmJobDeadLetterUseCase inner)
        {
            _inner = inner;
            return this;
        }

        public Task<Result<ConfirmJobDeadLetterResultDto>> ExecuteAsync(
            ConfirmJobDeadLetterCommand input, CancellationToken cancellationToken = default)
        {
            if (_interrupted) return _inner.ExecuteAsync(input, cancellationToken);
            _interrupted = true;
            return Task.FromResult(Result.Ok(ConfirmJobDeadLetterResultDto.Hold));
        }
    }
}
