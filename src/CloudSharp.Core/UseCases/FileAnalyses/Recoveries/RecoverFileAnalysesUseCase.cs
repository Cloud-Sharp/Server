using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.FileAnalyses.Event;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using CloudSharp.Core.UseCases.FileAnalyses.Execution;
using CloudSharp.Core.UseCases.FileAnalyses.MalwareScanCompletions;
using CloudSharp.Core.UseCases.Workers;
using FluentResults;

namespace CloudSharp.Core.UseCases.FileAnalyses.Recoveries;

public sealed class RecoverFileAnalysesUseCase : IUseCase<RecoverFileAnalysesCommand, RecoverFileAnalysesResultDto>
{
    private IFileAnalysisMaintenanceReader MaintenanceReader { get; }
    private IFileAnalysisWriter AnalysisWriter { get; }
    private IFileWriter FileWriter { get; }
    private IFileAccessReader FileAccessReader { get; }
    private IEventCollector Collector { get; }
    private FileAnalysisPlanningWorkflow PlanningWorkflow { get; }
    private IUnitOfWork UnitOfWork { get; }
    private ITransactionExecutor TransactionExecutor { get; }
    private IClock Clock { get; }
    private FileAnalysisWorkerSettings Settings { get; }

    private JobDeliveryGuard Delivery { get; }

    public RecoverFileAnalysesUseCase(
        IFileAnalysisMaintenanceReader maintenanceReader,
        IAdminFileReader adminFileReader,
        IFileAccessReader fileAccessReader,
        IFileAnalysisReader analysisReader,
        IMalwareScanPolicyReader scanPolicyReader,
        IFileAnalysisWriter analysisWriter,
        IFileWriter fileWriter,
        IEventCollector collector,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock,
        FileAnalysisWorkerSettings settings,
        JobDeliveryGuard delivery)
    {
        Delivery = delivery;
        MaintenanceReader = maintenanceReader;
        AnalysisWriter = analysisWriter;
        FileWriter = fileWriter;
        FileAccessReader = fileAccessReader;
        Collector = collector;
        PlanningWorkflow = new FileAnalysisPlanningWorkflow(
            adminFileReader, fileAccessReader, analysisReader, scanPolicyReader,
            analysisWriter, fileWriter, unitOfWork, clock, settings);
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
        Settings = settings;
    }

    public async Task<Result<RecoverFileAnalysesResultDto>> ExecuteAsync(
        RecoverFileAnalysesCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new RecoverFileAnalysesCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<RecoverFileAnalysesResultDto>();
        }

        cancellationToken.ThrowIfCancellationRequested();
        var now = Clock.UtcNow;
        var maintenance = Settings.Maintenance;
        var cutoff = now - maintenance.GracePeriod;
        var size = maintenance.BatchSize;
        var pending = await RecoverBatchAsync(
            after => MaintenanceReader.ReadPendingForRedeliveryAsync(
                cutoff, cutoff - Settings.Retry.MaximumBackoff, size, after, cancellationToken),
            analysis => analysis.PublicId,
            analysis => RecoverAnalysisAsync(analysis, FileAnalysisStatus.Pending, now, cancellationToken));
        if (pending.IsFailed) return Result.Fail<RecoverFileAnalysesResultDto>(pending.Errors);

        var timedOutCount = 0;
        foreach (var type in Enum.GetValues<FileAnalysisType>())
        {
            var before = cutoff - Settings.Executors[type].Timeout;
            var timedOut = await RecoverBatchAsync(
                after => MaintenanceReader.ReadTimedOutAsync(type, before, size, after, cancellationToken),
                analysis => analysis.PublicId,
                async analysis =>
                {
                    var result = await RecoverAnalysisAsync(analysis, FileAnalysisStatus.Processing, now, cancellationToken);
                    return result.IsFailed && FileAnalysisExecutionPolicy.HasCode(
                        result.Errors, ErrorCodes.Common.PreconditionFailed) ? Result.Ok(false) : result;
                });
            if (timedOut.IsFailed) return Result.Fail<RecoverFileAnalysesResultDto>(timedOut.Errors);
            timedOutCount += timedOut.Value;
        }

        var unplanned = await RecoverBatchAsync(
            after => MaintenanceReader.ReadUnplannedFilePublicIdsAsync(
                now - maintenance.UnplannedFileLookback, cutoff, size, after, cancellationToken),
            id => id, id => ReplanAsync(id, cancellationToken));
        if (unplanned.IsFailed) return Result.Fail<RecoverFileAnalysesResultDto>(unplanned.Errors);

        return Result.Ok(new RecoverFileAnalysesResultDto(pending.Value, timedOutCount, unplanned.Value));
    }

    // 격리·전달 중인 후보가 첫 페이지를 채워도 다음 복구 대상을 확인한다.
    private async Task<Result<int>> RecoverBatchAsync<T>(
        Func<Guid?, Task<Result<IReadOnlyList<T>>>> readPage, Func<T, Guid> publicId, Func<T, Task<Result<bool>>> recover)
    {
        var limit = Settings.Maintenance.BatchSize;
        Guid? after = null;
        var count = 0;
        while (count < limit)
        {
            var page = await readPage(after);
            if (page.IsFailed) return Result.Fail<int>(page.Errors);
            foreach (var candidate in page.Value)
            {
                var result = await recover(candidate);
                if (result.IsFailed) return Result.Fail<int>(result.Errors);
                if (result.Value && ++count == limit) return Result.Ok(count);
            }
            if (page.Value.Count < limit) break;
            after = publicId(page.Value[^1]);
        }
        return Result.Ok(count);
    }

    private Task<Result<bool>> ReplanAsync(Guid filePublicId, CancellationToken cancellationToken) =>
        TransactionExecutor.ExecuteAsync<bool>(async ct =>
        {
            var locked = await MaintenanceReader.ReadUnplannedFileForUpdateAsync(filePublicId, ct);
            if (locked.IsFailed) return Result.Fail<bool>(locked.Errors);
            if (locked.Value is not { } id) return Result.Ok(false);

            var allowed = await Delivery.CanRecoverAsync("FileCreated", id, ct);
            if (allowed.IsFailed || !allowed.Value) return allowed;

            var prepared = await PlanningWorkflow.PrepareAsync(id, ct);
            if (prepared.IsFailed) return Result.Fail<bool>(prepared.Errors);
            if (prepared.Value is not { } plan) return Result.Ok(false);

            var saved = await PlanningWorkflow.SaveAsync(plan, ct);
            return saved.IsFailed ? Result.Fail<bool>(saved.Errors) : Result.Ok(plan.Analyses.Count > 0);
        }, cancellationToken: cancellationToken);

    private Task<Result<bool>> RecoverAnalysisAsync(
        FileAnalysis candidate, FileAnalysisStatus expected, DateTimeOffset now, CancellationToken cancellationToken) =>
        TransactionExecutor.ExecuteAsync<bool>(async ct =>
        {
            var locked = await MaintenanceReader.ReadAnalysisForUpdateAsync(candidate.PublicId, ct);
            if (locked.IsFailed) return Result.Fail<bool>(locked.Errors);
            if (locked.Value is not { } analysis || analysis.Status != expected
                || analysis.AnalysisType != candidate.AnalysisType)
                return Result.Ok(false);

            var cutoff = now - Settings.Maintenance.GracePeriod;
            var due = expected == FileAnalysisStatus.Pending
                ? analysis.CreatedAt < cutoff - (analysis.Attempt == 0 ? TimeSpan.Zero : Settings.Retry.MaximumBackoff)
                : analysis.StartedAt < cutoff - Settings.Executors[analysis.AnalysisType].Timeout;
            if (!due) return Result.Ok(false);

            var allowed = await Delivery.CanRecoverAsync("FileAnalysisPlanned", analysis.PublicId, ct);
            if (allowed.IsFailed || !allowed.Value) return allowed;

            if (expected == FileAnalysisStatus.Processing)
            {
                var failed = await FailTimedOutAsync(analysis, now, ct);
                return failed.IsFailed ? Result.Fail<bool>(failed.Errors) : Result.Ok(true);
            }

            Collector.Add(new FileAnalysisPlanned(analysis.PublicId, analysis.AnalysisType, now, now));
            var saved = await UnitOfWork.SaveChangesAsync(ct);
            return saved.IsFailed ? Result.Fail<bool>(saved.Errors) : Result.Ok(true);
        }, cancellationToken: cancellationToken);

    private async Task<Result> FailTimedOutAsync(
        FileAnalysis analysis,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var failed = analysis.Fail(ErrorCodes.FileAnalysis.Timeout, now);
        if (failed.IsFailed)
        {
            return failed;
        }

        var updated = await AnalysisWriter.UpdateAsync(
            analysis, FileAnalysisStatus.Processing, analysis.JobId, cancellationToken);
        if (updated.IsFailed)
        {
            return updated;
        }

        var failureSaved = await UnitOfWork.SaveChangesAsync(cancellationToken);
        if (failureSaved.IsFailed)
        {
            return Result.Fail(failureSaved.Errors);
        }

        var retryScheduled = false;
        if (FileAnalysisExecutionPolicy.CanRetry(analysis, ErrorCodes.FileAnalysis.Timeout, Settings))
        {
            var availableAt = FileAnalysisExecutionPolicy.RetryAvailableAt(now, analysis.Attempt, Settings.Retry);
            var retry = analysis.ScheduleRetry(now, availableAt);
            if (retry.IsSuccess)
            {
                var added = await AnalysisWriter.AddAsync(retry.Value, cancellationToken);
                if (added.IsFailed)
                {
                    return added;
                }

                retryScheduled = true;
            }
        }

        if (!retryScheduled && analysis.AnalysisType == FileAnalysisType.MalwareScan)
        {
            var applied = await new ApplyMalwareScanResultStep(FileAccessReader, FileWriter, now)
                .ExecuteAsync(analysis.FileId, FileScanStatus.Failed, cancellationToken);
            if (applied.IsFailed)
            {
                return applied;
            }
        }

        var saved = await UnitOfWork.SaveChangesAsync(cancellationToken);
        return saved.IsFailed ? Result.Fail(saved.Errors) : Result.Ok();
    }
}
