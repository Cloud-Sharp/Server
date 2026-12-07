using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Abstractions.Persistence.Trash;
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
    public async Task ExecuteAsync_ShouldStageCleanupCutoffsInDependencyOrder()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var cleaner = new RecordingCleaner(harness);
        var useCase = CreateUseCase(harness, cleaner);

        // Act
        var result = await useCase.ExecuteAsync(new());

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(cleaner.Calls, Is.EqualTo(new[]
        {
            ("operations", Now - OperationRetention),
            ("share-links", Now - ContentRetention),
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
        var useCase = CreateUseCase(harness, cleaner);

        // Act
        var result = await useCase.ExecuteAsync(new());

        // Assert
        AssertError(result, ErrorCodes.Common.DependencyUnavailable);
        Assert.That(cleaner.Calls, Is.EqualTo(new[] { ("operations", Now - OperationRetention) }));
        Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.Zero);
        Assert.That(harness.Transaction.CommitCount, Is.Zero);
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
    }

    [Test]
    public async Task ExecuteAsync_ShouldStopCleanupAndRollBackAfterShareLinkDeleteFailure()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var cleaner = new RecordingCleaner(harness) { ShareLinkFailure = CommonError.DependencyUnavailable() };
        var useCase = CreateUseCase(harness, cleaner);

        // Act
        var result = await useCase.ExecuteAsync(new());

        // Assert
        AssertError(result, ErrorCodes.Common.DependencyUnavailable);
        Assert.That(cleaner.Calls, Is.EqualTo(new[]
        {
            ("operations", Now - OperationRetention),
            ("share-links", Now - ContentRetention),
        }));
        Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.Zero);
        Assert.That(harness.Transaction.CommitCount, Is.Zero);
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
    }

    private static CleanupPurgedContentUseCase CreateUseCase(TrashWriteHarness harness, RecordingCleaner cleaner) =>
        new(cleaner, cleaner, harness.UnitOfWork, harness.Transaction, harness.Clock, ContentRetention, OperationRetention);

    /// <summary>항목 정리와 공유 링크 정리의 호출 순서를 한 목록에 기록한다.</summary>
    private sealed class RecordingCleaner(TrashWriteHarness harness) : IPurgedContentCleaner, IShareLinkCleaner
    {
        public List<(string Kind, DateTimeOffset Cutoff)> Calls { get; } = [];
        public IError? OperationFailure { get; init; }
        public IError? ShareLinkFailure { get; init; }

        public Task<Result> DeleteForPurgedContentAsync(
            DateTimeOffset purgedAtCutoff, CancellationToken cancellationToken = default)
        {
            Record("share-links", purgedAtCutoff);
            return Task.FromResult(ShareLinkFailure is { } error ? Result.Fail(error) : Result.Ok());
        }

        public Task<Result<int>> DeleteEndedAsync(
            DateTimeOffset cutoff, int batchSize, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("TR-09 deletes only links of purged content.");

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
