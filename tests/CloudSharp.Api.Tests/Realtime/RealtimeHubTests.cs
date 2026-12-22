using CloudSharp.Api.Realtime;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Domain.Mounts.Event;
using CloudSharp.Core.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CloudSharp.Api.Tests.Realtime;

[TestFixture]
public sealed class RealtimeHubTests
{
    [Test]
    public async Task PollAsync_ShouldRetainLastReadPositionAcrossRedisOutageForAllCurrentConnections()
    {
        var message = EventCatalog.Map(new MountUpdated(Guid.CreateVersion7(), 2,
            Guid.CreateVersion7(), DateTimeOffset.UtcNow))!.Message;
        var stream = new Stream(
            new("10-0", false, []), null, null, new("11-0", false, [message]), new("20-0", true, []));
        using var hub = new RealtimeHub(stream, NullLogger<RealtimeHub>.Instance);
        using var first = hub.Subscribe();
        using var second = hub.Subscribe();
        await hub.PollAsync(default);
        await hub.PollAsync(default);
        await hub.PollAsync(default);
        Assert.That(first.Queue.Reader.TryRead(out _), Is.False);
        await hub.PollAsync(default);
        await hub.PollAsync(default);
        Assert.That(stream.Positions, Is.EqualTo(new string?[] { null, "10-0", "10-0", "10-0", "11-0" }));
        foreach (var subscription in new[] { first, second })
        {
            Assert.That(subscription.Queue.Reader.TryRead(out var change), Is.True);
            Assert.That(change, Is.EqualTo(message));
            Assert.That(subscription.Queue.Reader.TryRead(out var reset), Is.True);
            Assert.That(reset, Is.Null);
        }
    }

    [Test]
    public async Task PollAsync_ShouldStartAtCurrentTailIfLastConnectionWasReplacedBetweenReads()
    {
        var stream = new Stream(new("10-0", false, []), new("50-0", false, []));
        using var hub = new RealtimeHub(stream, NullLogger<RealtimeHub>.Instance);
        using (hub.Subscribe())
        {
            await hub.PollAsync(default);
        }
        using var replacement = hub.Subscribe();
        await hub.PollAsync(default);
        Assert.That(stream.Positions, Is.EqualTo(new string?[] { null, null }));
        Assert.That(replacement.Ready.Task.IsCompletedSuccessfully, Is.True);
        Assert.That(replacement.Queue.Reader.TryRead(out _), Is.False);
    }

    private sealed class Stream(params RealtimeBatch?[] batches) : IRealtimeStream
    {
        public List<string?> Positions { get; } = [];

        public Task<RealtimeBatch?> ReadAsync(string? after, CancellationToken cancellationToken)
        {
            Positions.Add(after);
            return Task.FromResult(batches[Positions.Count - 1]);
        }
    }
}
