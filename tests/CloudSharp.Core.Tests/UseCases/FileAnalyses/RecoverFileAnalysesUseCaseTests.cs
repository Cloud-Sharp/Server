using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Workers;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases.FileAnalyses.Recoveries;
using NUnit.Framework;
using ContentFile = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Tests.UseCases.FileAnalyses;

public sealed class RecoverFileAnalysesUseCaseTests
{
    [TestCase(TestName = "FA-03-NULL ExecuteAsync_ShouldThrowArgumentNullException")]
    public void ExecuteAsync_ShouldThrowArgumentNullException()
    {
        var harness = new FileAnalysisTestHarness();

        Assert.ThrowsAsync<ArgumentNullException>(async () => await harness.Recover.ExecuteAsync(null!));

        harness.AssertNoDependencyCalls();
    }

    [TestCase(TestName = "FA-03-02 ExecuteAsync_ShouldRedeliverOnlyEligiblePendingAnalysesIndividually")]
    public async Task ExecuteAsync_ShouldRedeliverOnlyEligiblePendingAnalysesIndividually()
    {
        var harness = new FileAnalysisTestHarness();
        var initial = Pending(1, FileAnalysisTestData.Now.AddMinutes(-2), attempt: 0);
        var retryRequest = Pending(2, FileAnalysisTestData.Now.AddMinutes(-2), attempt: 0);
        var eligibleRetry = Pending(3, FileAnalysisTestData.Now.AddMinutes(-7), attempt: 1);
        var excludedRetry = Pending(4, FileAnalysisTestData.Now.AddMinutes(-4), attempt: 1);
        harness.PendingRecoveryCandidates = [initial, retryRequest, eligibleRetry];

        var result = await harness.Recover.ExecuteAsync(new RecoverFileAnalysesCommand());

        var dto = FileAnalysisTestData.Success(result);
        Assert.That(dto.RedeliveredCount, Is.EqualTo(3));
        Assert.That(dto.TimedOutCount, Is.Zero);
        Assert.That(dto.ReplannedFileCount, Is.Zero);
        Assert.That(harness.PendingMaintenanceReads, Is.EqualTo(new[]
        {
            (FileAnalysisTestData.Now.AddMinutes(-1), FileAnalysisTestData.Now.AddMinutes(-6), 100),
        }));
        Assert.That(harness.PlannedEvents.Select(item => item.AnalysisPublicId),
            Is.EqualTo(new[] { initial.PublicId, retryRequest.PublicId, eligibleRetry.PublicId }));
        Assert.That(harness.PlannedEvents.Select(item => item.AnalysisPublicId), Does.Not.Contain(excludedRetry.PublicId));
        Assert.That(harness.PlannedEvents.Select(item => item.AnalysisType),
            Is.EqualTo(new[] { initial.AnalysisType, retryRequest.AnalysisType, eligibleRetry.AnalysisType }));
        Assert.That(harness.PlannedEvents.Select(item => item.AvailableAt), Is.All.EqualTo(FileAnalysisTestData.Now));
        Assert.That(harness.AnalysisAdds, Is.Empty);
        Assert.That(harness.AnalysisUpdates, Is.Empty);
        Assert.That(harness.Saves, Has.Count.EqualTo(3));
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(3));
        Assert.That(harness.PlannedEvents.Select(item => item.TransactionId).Distinct().Count(), Is.EqualTo(3));
        Assert.That(harness.AnalysisAdds, Is.Empty);
        Assert.That(harness.MetadataCalls, Is.Empty);
        Assert.That(harness.ScanCalls, Is.Empty);
        Assert.That(harness.ThumbnailCalls, Is.Empty);
    }

    [TestCase(TestName = "FA-03-03 ExecuteAsync_ShouldFailTimedOutAnalysisAndScheduleRetry")]
    public async Task ExecuteAsync_ShouldFailTimedOutAnalysisAndScheduleRetry()
    {
        var harness = new FileAnalysisTestHarness();
        var timedOut = Processing(1, FileAnalysisType.Metadata, FileAnalysisTestData.Now.AddMinutes(-4), attempt: 1);
        harness.TimedOutRecoveryCandidates = [timedOut];

        var result = await harness.Recover.ExecuteAsync(new RecoverFileAnalysesCommand());

        var dto = FileAnalysisTestData.Success(result);
        Assert.That(dto.TimedOutCount, Is.EqualTo(1));
        Assert.That(harness.TimedOutReads, Has.Count.EqualTo(Enum.GetValues<FileAnalysisType>().Length));
        Assert.That(harness.TimedOutReads.Select(item => item.StartedBefore),
            Is.All.EqualTo(FileAnalysisTestData.Now.AddMinutes(-3)));
        Assert.That(harness.TimedOutReads.Select(item => item.BatchSize), Is.All.EqualTo(100));
        var update = harness.AnalysisUpdates.Single();
        Assert.That(update.Analysis.PublicId, Is.EqualTo(timedOut.PublicId));
        Assert.That(update.Analysis.Status, Is.EqualTo(FileAnalysisStatus.Failed));
        Assert.That(update.Analysis.ErrorCode, Is.EqualTo(FileAnalysisTestData.Timeout));
        Assert.That(update.ExpectedStatus, Is.EqualTo(FileAnalysisStatus.Processing));
        Assert.That(update.ExpectedJobId, Is.EqualTo(timedOut.JobId));
        var retry = harness.AnalysisAdds.Single().Analysis;
        Assert.That(retry.ExecutionSequence, Is.EqualTo(timedOut.ExecutionSequence + 1));
        Assert.That(retry.Status, Is.EqualTo(FileAnalysisStatus.Pending));
        Assert.That(retry.Attempt, Is.EqualTo(timedOut.Attempt));
        Assert.That(retry.SchemaVersion, Is.EqualTo(timedOut.SchemaVersion));
        Assert.That(retry.Provider, Is.EqualTo(timedOut.Provider));
        Assert.That(retry.ModelVersion, Is.EqualTo(timedOut.ModelVersion));
        var planned = harness.PlannedEvents.Single();
        Assert.That(planned.AnalysisPublicId, Is.EqualTo(retry.PublicId));
        Assert.That(planned.AvailableAt, Is.EqualTo(FileAnalysisTestData.Now.AddSeconds(30)));
        Assert.That(update.TransactionId, Is.EqualTo(harness.AnalysisAdds.Single().TransactionId));
        Assert.That(planned.TransactionId, Is.EqualTo(update.TransactionId));
        harness.AssertFailedOutcomeInTransaction(timedOut.PublicId, FileAnalysisTestData.Timeout, update.TransactionId);
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));
        Assert.That(harness.MetadataCalls, Is.Empty);
        Assert.That(harness.ScanCalls, Is.Empty);
        Assert.That(harness.ThumbnailCalls, Is.Empty);
    }

    [TestCase(TestName = "FA-03-04 ExecuteAsync_ShouldFailFileScanWhenMalwareRetriesAreExhausted")]
    public async Task ExecuteAsync_ShouldFailFileScanWhenMalwareRetriesAreExhausted()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(scanStatus: FileScanStatus.Pending);
        var timedOut = Processing(1, FileAnalysisType.MalwareScan, FileAnalysisTestData.Now.AddMinutes(-4), attempt: 3, file);
        harness.SeedFile(file);
        harness.TimedOutRecoveryCandidates = [timedOut];

        var result = await harness.Recover.ExecuteAsync(new RecoverFileAnalysesCommand());

        var dto = FileAnalysisTestData.Success(result);
        Assert.That(dto.TimedOutCount, Is.EqualTo(1));
        var update = harness.AnalysisUpdates.Single();
        Assert.That(update.Analysis.Status, Is.EqualTo(FileAnalysisStatus.Failed));
        Assert.That(update.Analysis.ErrorCode, Is.EqualTo(FileAnalysisTestData.Timeout));
        var fileUpdate = harness.FileUpdates.Single();
        Assert.That(fileUpdate.ExpectedVersion, Is.EqualTo(file.Version));
        Assert.That(fileUpdate.File.ScanStatus, Is.EqualTo(FileScanStatus.Failed));
        Assert.That(fileUpdate.File.Version, Is.EqualTo(file.Version + 1));
        Assert.That(fileUpdate.File.UpdatedAt, Is.EqualTo(FileAnalysisTestData.Now));
        Assert.That(fileUpdate.TransactionId, Is.EqualTo(update.TransactionId));
        Assert.That(harness.AnalysisAdds, Is.Empty);
        Assert.That(harness.PlannedEvents, Is.Empty);
        var scanEvent = harness.ScanEvents.Single();
        Assert.That(scanEvent.FilePublicId, Is.EqualTo(file.PublicId));
        Assert.That(scanEvent.Status, Is.EqualTo(FileScanStatus.Failed));
        Assert.That(scanEvent.TransactionId, Is.EqualTo(update.TransactionId));
        harness.AssertFailedOutcomeInTransaction(timedOut.PublicId, FileAnalysisTestData.Timeout, update.TransactionId);
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));
    }

    [TestCase(TestName = "FA-03-05 ExecuteAsync_ShouldRollbackTimedOutConflictWithoutCountingIt")]
    public async Task ExecuteAsync_ShouldRollbackTimedOutConflictWithoutCountingIt()
    {
        var harness = new FileAnalysisTestHarness();
        var timedOut = Processing(1, FileAnalysisType.MalwareScan, FileAnalysisTestData.Now.AddMinutes(-4), attempt: 1);
        harness.TimedOutRecoveryCandidates = [timedOut];
        harness.SaveOutcomes.Enqueue(FileAnalysisTestData.Error(ErrorCodes.Common.PreconditionFailed));

        var result = await harness.Recover.ExecuteAsync(new RecoverFileAnalysesCommand());

        var dto = FileAnalysisTestData.Success(result);
        Assert.That(dto.TimedOutCount, Is.Zero);
        Assert.That(harness.AnalysisUpdates, Has.Count.EqualTo(1));
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
        Assert.That(harness.Transaction.CommitCount, Is.Zero);
        Assert.That(harness.CommittedCalls, Is.Empty);
        Assert.That(harness.AnalysisAdds, Is.Empty);
        Assert.That(harness.PlannedEvents, Is.Empty);
        Assert.That(harness.FileUpdates, Is.Empty);
    }

    [TestCase(TestName = "FA-03-06 ExecuteAsync_ShouldReplanEligibleFile")]
    public async Task ExecuteAsync_ShouldReplanEligibleFile()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(
            scanStatus: FileScanStatus.Skipped,
            createdAt: new DateTimeOffset(2026, 12, 1, 11, 58, 0, TimeSpan.Zero));
        harness.SeedFile(file);
        harness.UnplannedFilePublicIds = [file.PublicId];

        var result = await harness.Recover.ExecuteAsync(new RecoverFileAnalysesCommand());

        var dto = FileAnalysisTestData.Success(result);
        Assert.That(dto.ReplannedFileCount, Is.EqualTo(1));
        Assert.That(harness.UnplannedReads, Is.EqualTo(new[]
        {
            (FileAnalysisTestData.Now.AddHours(-24), FileAnalysisTestData.Now.AddMinutes(-1), 100),
        }));
        var add = harness.AnalysisAdds.Single();
        Assert.That(add.Analysis.AnalysisType, Is.EqualTo(FileAnalysisType.Metadata));
        Assert.That(add.Analysis.FileId, Is.EqualTo(file.Id));
        Assert.That(add.Analysis.ExecutionSequence, Is.EqualTo(1));
        var planned = harness.PlannedEvents.Single();
        Assert.That(planned.AnalysisPublicId, Is.EqualTo(add.Analysis.PublicId));
        Assert.That(planned.TransactionId, Is.EqualTo(add.TransactionId));
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));
    }

    [Test]
    public async Task ExecuteAsync_ShouldSkipDisabledScanInReplanTransaction()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(version: 7);
        harness.ScanPolicy = FileAnalysisTestData.ScanPolicy(enabled: false);
        harness.SeedFile(file);
        harness.UnplannedFilePublicIds = [file.PublicId];

        var result = await harness.Recover.ExecuteAsync(new RecoverFileAnalysesCommand());

        var dto = FileAnalysisTestData.Success(result);
        Assert.That(dto.ReplannedFileCount, Is.EqualTo(1));
        var transactionId = harness.Transaction.CommittedTransactionIds.Single();
        Assert.That(harness.Transaction.TransactionIds, Is.EqualTo(new[] { transactionId }));
        var add = harness.AnalysisAdds.Single();
        Assert.That(add.Analysis.AnalysisType, Is.EqualTo(FileAnalysisType.Metadata));
        Assert.That(add.TransactionId, Is.EqualTo(transactionId));
        var update = harness.FileUpdates.Single();
        Assert.That(update.ExpectedVersion, Is.EqualTo(7));
        Assert.That(update.File.ScanStatus, Is.EqualTo(FileScanStatus.Skipped));
        Assert.That(update.TransactionId, Is.EqualTo(transactionId));
        Assert.That(harness.Saves.Single().TransactionId, Is.EqualTo(transactionId));
    }

    [Test]
    public async Task ExecuteAsync_ShouldRollbackReplanOnSaveFailure()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        harness.SeedFile(file);
        harness.UnplannedFilePublicIds = [file.PublicId];
        harness.SaveOutcomes.Enqueue(FileAnalysisTestData.Error(ErrorCodes.Common.DependencyUnavailable));

        var result = await harness.Recover.ExecuteAsync(new RecoverFileAnalysesCommand());

        FileAnalysisTestData.Failure(result, ErrorCodes.Common.DependencyUnavailable);
        Assert.That(harness.AnalysisAdds.Select(item => item.Analysis.AnalysisType),
            Is.EqualTo(new[] { FileAnalysisType.MalwareScan, FileAnalysisType.Metadata }));
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
        Assert.That(harness.Transaction.CommitCount, Is.Zero);
        Assert.That(harness.CommittedCalls, Is.Empty);
    }

    [TestCase(TestName = "FA-03-07 ExecuteAsync_ShouldStopAfterDependencyFailureAndPreservePriorCommit")]
    public async Task ExecuteAsync_ShouldStopAfterDependencyFailureAndPreservePriorCommit()
    {
        var harness = new FileAnalysisTestHarness();
        var first = Pending(1, FileAnalysisTestData.Now.AddMinutes(-7));
        var second = Pending(2, FileAnalysisTestData.Now.AddMinutes(-7));
        var third = Pending(3, FileAnalysisTestData.Now.AddMinutes(-7));
        harness.PendingRecoveryCandidates = [first, second, third];
        harness.TimedOutRecoveryCandidates = [Processing(4, FileAnalysisType.Metadata, FileAnalysisTestData.Now.AddMinutes(-10))];
        harness.UnplannedFilePublicIds = [PublicId(450_101)];
        harness.SaveOutcomes.Enqueue(null);
        harness.SaveOutcomes.Enqueue(FileAnalysisTestData.Error(ErrorCodes.Common.DependencyUnavailable));

        var result = await harness.Recover.ExecuteAsync(new RecoverFileAnalysesCommand());

        FileAnalysisTestData.Failure(result, ErrorCodes.Common.DependencyUnavailable);
        Assert.That(harness.PlannedEvents.Select(item => item.AnalysisPublicId),
            Is.EqualTo(new[] { first.PublicId, second.PublicId }));
        Assert.That(harness.PlannedEvents.Select(item => item.AnalysisPublicId), Does.Not.Contain(third.PublicId));
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
        Assert.That(harness.Saves, Has.Count.EqualTo(2));
        Assert.That(harness.TimedOutReads, Is.Empty);
        Assert.That(harness.UnplannedReads, Is.Empty);
        Assert.That(harness.UnplannedReads, Is.Empty);
        Assert.That(harness.CommittedCalls, Does.Contain("analysis.event-planned"));
        Assert.That(harness.RolledBackCalls, Does.Contain("analysis.event-planned"));
    }

    [TestCase(TestName = "FA-03-08 ExecuteAsync_ShouldReturnZeroCountsWhenRecoveryIsEmpty")]
    public async Task ExecuteAsync_ShouldReturnZeroCountsWhenRecoveryIsEmpty()
    {
        var harness = new FileAnalysisTestHarness();

        var result = await harness.Recover.ExecuteAsync(new RecoverFileAnalysesCommand());

        var dto = FileAnalysisTestData.Success(result);
        Assert.That(dto.RedeliveredCount, Is.Zero);
        Assert.That(dto.TimedOutCount, Is.Zero);
        Assert.That(dto.ReplannedFileCount, Is.Zero);
        Assert.That(harness.PendingMaintenanceReads, Has.Count.EqualTo(1));
        Assert.That(harness.TimedOutReads, Has.Count.EqualTo(Enum.GetValues<FileAnalysisType>().Length));
        Assert.That(harness.UnplannedReads, Has.Count.EqualTo(1));
        harness.AssertNoWrites();
        Assert.That(harness.Transaction.TransactionIds, Is.Empty);
    }

    [TestCase(JobPublicationStatus.Processing, null, 0)]
    [TestCase(JobPublicationStatus.Published, JobExecutionStatus.Processing, 0)]
    [TestCase(JobPublicationStatus.Published, JobExecutionStatus.Dead, 0)]
    [TestCase(JobPublicationStatus.Published, null, 3)]
    public async Task ExecuteAsync_ShouldGateRedeliveryTimeoutAndPlanning(
        JobPublicationStatus publication, JobExecutionStatus? status, int alertCount)
    {
        var harness = new FileAnalysisTestHarness();
        var now = FileAnalysisTestData.Now;
        var pending = Pending(1, now.AddMinutes(-10));
        var processing = Processing(2, FileAnalysisType.Metadata, now.AddMinutes(-10));
        var file = FileAnalysisTestData.File(scanStatus: FileScanStatus.Skipped);
        harness.SeedFile(file);
        harness.PendingRecoveryCandidates = [pending];
        harness.TimedOutRecoveryCandidates = [processing];
        harness.UnplannedFilePublicIds = [file.PublicId];
        harness.Deliveries.Snapshot = (type, id) => new(id, type, 1, "METADATA",
            publication, now.AddMinutes(-2), now, status is null ? [] :
                [new(type == "FileCreated" ? Consumers.FileAnalysis : Consumers.Metadata, status.Value, null)]);

        var result = FileAnalysisTestData.Success(await harness.Recover.ExecuteAsync(new()));
        Assert.That(result.RedeliveredCount + result.TimedOutCount + result.ReplannedFileCount, Is.Zero);
        Assert.That(harness.Deliveries.Reads, Is.EqualTo(new[]
        {
            ("FileAnalysisPlanned", pending.PublicId), ("FileAnalysisPlanned", processing.PublicId),
            ("FileCreated", file.PublicId),
        }));
        Assert.That(harness.Deliveries.Alerts, Has.Count.EqualTo(alertCount));
        Assert.That(harness.AnalysisAdds, Is.Empty);
        Assert.That(harness.AnalysisUpdates, Is.Empty);
        Assert.That(harness.PlannedEvents, Is.Empty);
        Assert.That(harness.Saves, Is.Empty);
    }

    [Test]
    public async Task ExecuteAsync_ShouldStopBeforeRedeliveryOnDeliveryReadFailure()
    {
        var harness = new FileAnalysisTestHarness();
        harness.PendingRecoveryCandidates = [Pending(1, FileAnalysisTestData.Now.AddMinutes(-10))];
        harness.Deliveries.Error = CommonError.DependencyUnavailable();
        var result = await harness.Recover.ExecuteAsync(new());
        Assert.That(result.Errors.Single(), Is.SameAs(harness.Deliveries.Error));
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
        Assert.That(harness.TimedOutReads, Is.Empty);
        Assert.That(harness.PlannedEvents, Is.Empty);
    }

    [Test]
    public async Task ExecuteAsync_ShouldContinuePastQuarantinedPage()
    {
        var harness = new FileAnalysisTestHarness
        {
            Settings = FileAnalysisTestData.Settings(maintenanceBatchSize: 1),
        };
        var now = FileAnalysisTestData.Now;
        var blocked = Pending(1, now.AddMinutes(-10));
        var ready = Pending(2, now.AddMinutes(-10));
        harness.PendingRecoveryCandidates = [blocked, ready];
        harness.Deliveries.Snapshot = (type, id) => id == blocked.PublicId
            ? new(id, type, 1, "METADATA", JobPublicationStatus.Dead, null, now, []) : null;
        var result = FileAnalysisTestData.Success(await harness.Recover.ExecuteAsync(new()));
        Assert.That(result.RedeliveredCount, Is.EqualTo(1));
        Assert.That(harness.PlannedEvents.Single().AnalysisPublicId, Is.EqualTo(ready.PublicId));
        Assert.That(harness.PendingMaintenanceReads, Has.Count.EqualTo(2));
    }

    private static FileAnalysis Pending(int suffix, DateTimeOffset createdAt, int attempt = 0) =>
        FileAnalysisTestData.Analysis(
            id: 500 + suffix, status: FileAnalysisStatus.Pending, attempt: attempt,
            createdAt: createdAt, sequence: suffix);

    private static FileAnalysis Processing(
        int suffix,
        FileAnalysisType type,
        DateTimeOffset startedAt,
        int attempt = 1,
        ContentFile? file = null) =>
        FileAnalysisTestData.Analysis(
            id: 500 + suffix, type: type, status: FileAnalysisStatus.Processing,
            file: file, attempt: attempt, createdAt: startedAt.AddMinutes(-1), startedAt: startedAt);

    private static Guid PublicId(long value) =>
        global::CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots.PublicId(value);
}
