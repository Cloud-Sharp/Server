using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.UseCases.Shares.Cleanups;
using CloudSharp.TestSupport.Fakes;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Shares.ShareTestData;

namespace CloudSharp.Core.Tests.UseCases.Shares.Cleanups;

[TestFixture]
public sealed class CleanupShareLinksUseCaseTests
{
    [TestCase(0)]
    [TestCase(3)]
    public async Task ExecuteAsync_ShouldDeleteEndedLinksAtRetentionCutoff(int deletedCount)
    {
        // Arrange
        var session = new FakePersistenceSession();
        var transaction = new FakeTransactionExecutor(session);
        var cleaner = new RecordingCleaner(session, Result.Ok(deletedCount));
        var useCase = new CleanupShareLinksUseCase(cleaner, transaction, new FakeClock(Now));

        // Act
        var result = await useCase.ExecuteAsync(new(25));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.EqualTo(deletedCount));
        Assert.That(cleaner.Deletes, Is.EqualTo(new[] { (Now.AddDays(-90), 25) }));
        Assert.That(transaction.CommitCount, Is.EqualTo(1));
        Assert.That(transaction.RollbackCount, Is.Zero);
    }

    [Test]
    public async Task ExecuteAsync_ShouldRollbackWhenDeletionFails()
    {
        // Arrange
        var session = new FakePersistenceSession();
        var transaction = new FakeTransactionExecutor(session);
        var cleaner = new RecordingCleaner(session, Result.Fail<int>(CommonError.DependencyUnavailable()));
        var useCase = new CleanupShareLinksUseCase(cleaner, transaction, new FakeClock(Now));

        // Act
        var result = await useCase.ExecuteAsync(new(25));

        // Assert
        AssertError(result, ErrorCodes.Common.DependencyUnavailable);
        Assert.That(transaction.CommitCount, Is.Zero);
        Assert.That(transaction.RollbackCount, Is.EqualTo(1));
    }

    private sealed class RecordingCleaner(FakePersistenceSession session, Result<int> outcome) : IShareLinkCleaner
    {
        public List<(DateTimeOffset Cutoff, int BatchSize)> Deletes { get; } = [];

        public Task<Result<int>> DeleteEndedAsync(
            DateTimeOffset cutoff, int batchSize, CancellationToken cancellationToken = default)
        {
            if (!session.IsTransactionActive)
            {
                throw new InvalidOperationException("Share link cleanup requires an active transaction.");
            }

            Deletes.Add((cutoff, batchSize));
            return Task.FromResult(outcome);
        }

        public Task<Result> DeleteForPurgedContentAsync(
            DateTimeOffset purgedAtCutoff, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The retention job deletes ended links only.");
    }
}
