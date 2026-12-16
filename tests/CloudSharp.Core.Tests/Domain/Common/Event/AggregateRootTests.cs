using CloudSharp.Core.Domain.Common.Event;
using NUnit.Framework;

namespace CloudSharp.Core.Tests.Domain.Common.Event;

[TestFixture]
public sealed class AggregateRootTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 9, 30, 15, TimeSpan.Zero);

    [Test]
    public void Raise_ShouldKeepEventsInRaisedOrder()
    {
        // Arrange
        var aggregate = new TestAggregate();
        var first = new TestDomainEvent(1, Now);
        var second = new TestDomainEvent(2, Now);
        var third = new TestDomainEvent(3, Now);

        // Act
        aggregate.Record(first);
        aggregate.Record(second);
        aggregate.Record(third);

        // Assert
        Assert.That(aggregate.DomainEvents, Is.EqualTo(new IDomainEvent[] { first, second, third }));
    }

    [Test]
    public void Raise_ShouldRejectNullEvent()
    {
        // Arrange
        var aggregate = new TestAggregate();

        // Act & Assert
        Assert.Throws<ArgumentNullException>(() => aggregate.Record(null!));
    }

    [Test]
    public void DomainEvents_ShouldExcludeEventsRaisedAfterRead()
    {
        // Arrange
        var aggregate = new TestAggregate();
        var first = new TestDomainEvent(1, Now);
        aggregate.Record(first);

        // Act
        var collected = aggregate.DomainEvents;
        aggregate.Record(new TestDomainEvent(2, Now));

        // Assert
        Assert.That(collected, Is.EqualTo(new IDomainEvent[] { first }));
    }

    [Test]
    public void DomainEvents_ShouldRejectModification()
    {
        // Arrange
        var aggregate = new TestAggregate();
        aggregate.Record(new TestDomainEvent(1, Now));

        // Act & Assert
        Assert.That(
            () => ((IList<IDomainEvent>)aggregate.DomainEvents)[0] = new TestDomainEvent(2, Now),
            Throws.TypeOf<NotSupportedException>());
    }

    [Test]
    public void RemoveDomainEvents_ShouldKeepEventsRaisedAfterCollection()
    {
        // Arrange
        var aggregate = new TestAggregate();
        aggregate.Record(new TestDomainEvent(1, Now));
        var committed = aggregate.DomainEvents;
        var raisedAfterCollection = new TestDomainEvent(2, Now);
        aggregate.Record(raisedAfterCollection);

        // Act
        aggregate.RemoveDomainEvents(committed);

        // Assert
        Assert.That(aggregate.DomainEvents, Is.EqualTo(new IDomainEvent[] { raisedAfterCollection }));
    }

    [Test]
    public void RemoveDomainEvents_ShouldKeepOrderOfRemainingEvents()
    {
        // Arrange
        var aggregate = new TestAggregate();
        var first = new TestDomainEvent(1, Now);
        var second = new TestDomainEvent(2, Now);
        var third = new TestDomainEvent(3, Now);
        aggregate.Record(first);
        aggregate.Record(second);
        aggregate.Record(third);

        // Act
        aggregate.RemoveDomainEvents([second]);

        // Assert
        Assert.That(aggregate.DomainEvents, Is.EqualTo(new IDomainEvent[] { first, third }));
    }

    [Test]
    public void RemoveDomainEvents_ShouldIgnoreUnknownEventIds()
    {
        // Arrange
        var aggregate = new TestAggregate();
        var raised = new TestDomainEvent(1, Now);
        aggregate.Record(raised);

        // Act
        aggregate.RemoveDomainEvents([new TestDomainEvent(1, Now)]);

        // Assert
        Assert.That(aggregate.DomainEvents, Is.EqualTo(new IDomainEvent[] { raised }));
    }

    [Test]
    public void RemoveDomainEvents_ShouldRejectNullEvents()
    {
        // Arrange
        var aggregate = new TestAggregate();

        // Act & Assert
        Assert.Throws<ArgumentNullException>(() => aggregate.RemoveDomainEvents(null!));
    }

    private sealed class TestAggregate : AggregateRoot
    {
        public void Record(IDomainEvent domainEvent) => Raise(domainEvent);
    }

    private sealed record TestDomainEvent(int Sequence, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
}
