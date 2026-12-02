using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.TestSupport.Fakes;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;

namespace CloudSharp.Core.Tests.UseCases.Tags;

internal sealed class TagWriteTestHarness
{
    public TagWriteTestHarness(SpaceStatus? latestSpaceStatus = SpaceStatus.Active)
    {
        if (latestSpaceStatus is { } status)
        {
            Spaces.Seed(Owner(Actor(), status).Space);
        }

        var session = new FakePersistenceSession();
        Tags = new RecordingTagStore(session);
        Links = new RecordingFileTagStore(session);
        UnitOfWork = new FakeUnitOfWork(session);
        Transaction = new FakeTransactionExecutor(session);
        UnitOfWork.BeforeSaveChanges = _ => WritesAtSave.Add(
            (Tags.Adds.Count, Tags.Updates.Count, Links.TagRemovals.Count, Links.Merges.Count));
    }

    public AuthorizedSpaceContext Context { get; } = TagTestData.AuthorizeSpace();
    public FakeSpaceRepository Spaces { get; } = new();
    public RecordingTagStore Tags { get; }
    public RecordingFileTagStore Links { get; }
    public FakeUnitOfWork UnitOfWork { get; }
    public FakeTransactionExecutor Transaction { get; }
    public FakeClock Clock { get; } = new(Now);
    public List<(int Adds, int Updates, int TagRemovals, int Merges)> WritesAtSave { get; } = [];

    public void AssertNoWrites()
    {
        Assert.That(Tags.Adds, Is.Empty);
        Assert.That(Tags.Updates, Is.Empty);
        Assert.That(Links.TagRemovals, Is.Empty);
        Assert.That(Links.Merges, Is.Empty);
        Assert.That(UnitOfWork.SaveChangesCallCount, Is.Zero);
    }

    public void AssertNoDependenciesCalled()
    {
        Assert.That(Spaces.SearchedIds, Is.Empty);
        Assert.That(Spaces.SearchedPublicIds, Is.Empty);
        Assert.That(Tags.Reads, Is.Empty);
        Assert.That(Tags.UpdateReads, Is.Empty);
        Assert.That(Tags.NameChecks, Is.Empty);
        AssertNoWrites();
        Assert.That(Transaction.CommitCount, Is.Zero);
        Assert.That(Transaction.RollbackCount, Is.Zero);
    }

    public void AssertCommitted()
    {
        Assert.That(Transaction.CommitCount, Is.EqualTo(1));
        Assert.That(Transaction.RollbackCount, Is.Zero);
    }

    public void AssertRolledBack()
    {
        Assert.That(Transaction.CommitCount, Is.Zero);
        Assert.That(Transaction.RollbackCount, Is.EqualTo(1));
    }
}
