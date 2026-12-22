using System.Buffers.Binary;
using CloudSharp.Core.Domain.Common.Event;
using NUnit.Framework;

namespace CloudSharp.Core.Tests.Domain.Common.Event;

[TestFixture]
public sealed class DomainEventTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 9, 30, 15, 123, TimeSpan.Zero);
    private static readonly Guid PublicId = Guid.Parse("01977b57-1b2c-7d3e-8f40-5a6b7c8d0601");

    [Test]
    public void Constructor_ShouldKeepOccurredAt()
    {
        // Act
        var domainEvent = new TestDomainEvent(PublicId, Now);

        // Assert
        Assert.That(domainEvent.OccurredAt, Is.EqualTo(Now));
        Assert.That(domainEvent.OccurredAt.Offset, Is.EqualTo(TimeSpan.Zero));
    }

    [Test]
    public void Constructor_ShouldIssueVersion7EventIdAtOccurredAt()
    {
        // Act
        var domainEvent = new TestDomainEvent(PublicId, Now);

        // Assert
        Assert.That(domainEvent.EventId.Version, Is.EqualTo(7));
        Assert.That(ReadUnixTimeMilliseconds(domainEvent.EventId), Is.EqualTo(Now.ToUnixTimeMilliseconds()));
    }

    [Test]
    public void Constructor_ShouldIssueNewEventIdForEachOccurrence()
    {
        // Act
        var first = new TestDomainEvent(PublicId, Now);
        var second = new TestDomainEvent(PublicId, Now);

        // Assert
        Assert.That(second.EventId, Is.Not.EqualTo(first.EventId));
        Assert.That(second, Is.Not.EqualTo(first));
    }

    [TestCase(9)]
    [TestCase(-5)]
    public void Constructor_ShouldRejectNonUtcOccurredAt(int offsetHours)
    {
        // Arrange
        var occurredAt = Now.ToOffset(TimeSpan.FromHours(offsetHours));

        // Act
        var exception = Assert.Throws<ArgumentException>(() => _ = new TestDomainEvent(PublicId, occurredAt));

        // Assert
        Assert.That(exception!.ParamName, Is.EqualTo("occurredAt"));
    }

    private static long ReadUnixTimeMilliseconds(Guid eventId)
        => (long)(BinaryPrimitives.ReadUInt64BigEndian(eventId.ToByteArray(bigEndian: true)) >> 16);

    private sealed record TestDomainEvent(Guid TargetPublicId, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
}
