using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.UseCases.Trash.Cleanups;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Trash.Cleanups;

[TestFixture]
public class CleanupPurgedContentUseCaseTests
{
    private static readonly TimeSpan ContentRetention = TimeSpan.FromDays(40);
    private static readonly TimeSpan OperationRetention = TimeSpan.FromDays(17);

    [Test]
    public async Task ExecuteAsync_ShouldStageBothCleanupCutoffsInDependencyOrder()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var cleaner = new RecordingCleaner(harness);
        var useCase = new CleanupPurgedContentUseCase(
            cleaner, harness.UnitOfWork, harness.Transaction, harness.Clock, ContentRetention, OperationRetention);

        // Act
        var result = await useCase.ExecuteAsync(new());

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(cleaner.Calls, Is.EqualTo(new[]
        {
            ("operations", Now - OperationRetention),
            ("content", Now - ContentRetention),
        }));
        Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.GreaterThanOrEqualTo(1));
        Assert.That(harness.Transaction.CommitCount, Is.GreaterThanOrEqualTo(1));
        Assert.That(harness.Transaction.RollbackCount, Is.Zero);
    }

    [Test]
    public async Task ExecuteAsync_ShouldStopCleanupAndRollBackAfterOperationDeleteFailure()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var cleaner = new RecordingCleaner(harness) { OperationFailure = CommonError.DependencyUnavailable() };
        var useCase = new CleanupPurgedContentUseCase(
            cleaner, harness.UnitOfWork, harness.Transaction, harness.Clock, ContentRetention, OperationRetention);

        // Act
        var result = await useCase.ExecuteAsync(new());

        // Assert
        AssertError(result, ErrorCodes.Common.DependencyUnavailable);
        Assert.That(cleaner.Calls, Is.EqualTo(new[] { ("operations", Now - OperationRetention) }));
        Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.Zero);
        Assert.That(harness.Transaction.CommitCount, Is.Zero);
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
    }

    private sealed class RecordingCleaner(TrashWriteHarness harness) : IPurgedContentCleaner
    {
        public List<(string Kind, DateTimeOffset Cutoff)> Calls { get; } = [];
        public IError? OperationFailure { get; init; }

        public Task<Result> DeleteExpiredContentAsync(
            DateTimeOffset purgedAtCutoff, CancellationToken cancellationToken = default)
        {
            Record("content", purgedAtCutoff);
            return Task.FromResult(Result.Ok());
        }

        public Task<Result> DeleteCompletedOperationsAsync(
            DateTimeOffset completedAtCutoff, CancellationToken cancellationToken = default)
        {
            Record("operations", completedAtCutoff);
            return Task.FromResult(OperationFailure is { } error ? Result.Fail(error) : Result.Ok());
        }

        private void Record(string kind, DateTimeOffset cutoff)
        {
            if (!harness.Session.IsTransactionActive)
            {
                throw new InvalidOperationException("Cleanup writes require a transaction.");
            }

            Calls.Add((kind, cutoff));
        }
    }
}
