using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using CloudSharp.Core.UseCases.FileAnalyses.Execution;
using CloudSharp.Core.UseCases.FileAnalyses.MalwareScanCompletions;
using CloudSharp.Core.UseCases.FileAnalyses.Planning;
using FluentResults;

namespace CloudSharp.Core.UseCases.FileAnalyses.Recoveries;

public sealed class RecoverFileAnalysesUseCase : IUseCase<RecoverFileAnalysesCommand, RecoverFileAnalysesResultDto>
{
    private IFileAnalysisMaintenanceReader MaintenanceReader { get; } = null!;
    private IFileAnalysisWriter AnalysisWriter { get; } = null!;
    private IFileWriter FileWriter { get; } = null!;
    private IFileAccessReader FileAccessReader { get; } = null!;
    private IFileAnalysisEventWriter EventWriter { get; } = null!;
    private IFileScanEventWriter ScanEventWriter { get; } = null!;
    private IUseCase<PlanFileAnalysesCommand, PlanFileAnalysesResultDto> Planner { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; } = null!;
    private FileAnalysisWorkerSettings Settings { get; } = null!;

    public RecoverFileAnalysesUseCase() { }

    internal RecoverFileAnalysesUseCase(
        IFileAnalysisMaintenanceReader maintenanceReader,
        IFileAnalysisWriter analysisWriter,
        IFileWriter fileWriter,
        IFileAccessReader fileAccessReader,
        IFileAnalysisEventWriter eventWriter,
        IFileScanEventWriter scanEventWriter,
        IUseCase<PlanFileAnalysesCommand, PlanFileAnalysesResultDto> planner,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock,
        FileAnalysisWorkerSettings settings)
    {
        MaintenanceReader = maintenanceReader;
        AnalysisWriter = analysisWriter;
        FileWriter = fileWriter;
        FileAccessReader = fileAccessReader;
        EventWriter = eventWriter;
        ScanEventWriter = scanEventWriter;
        Planner = planner;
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

        if (MaintenanceReader is null || AnalysisWriter is null || FileWriter is null || FileAccessReader is null
            || EventWriter is null || ScanEventWriter is null || Planner is null || UnitOfWork is null
            || TransactionExecutor is null || Clock is null || Settings is null)
        {
            return Result.Fail<RecoverFileAnalysesResultDto>(CommonError.DependencyUnavailable());
        }

        var now = Clock.UtcNow;
        var maintenance = Settings.Maintenance;
        var pending = await MaintenanceReader.ReadPendingForRedeliveryAsync(
            now - maintenance.GracePeriod,
            now - maintenance.GracePeriod - Settings.Retry.MaximumBackoff,
            maintenance.BatchSize,
            cancellationToken);
        if (pending.IsFailed)
        {
            return Result.Fail<RecoverFileAnalysesResultDto>(pending.Errors);
        }

        var redeliveredCount = 0;
        foreach (var analysis in pending.Value)
        {
            var redelivered = await TransactionExecutor.ExecuteAsync(
                async ct =>
                {
                    var planned = await EventWriter.AddPlannedAsync(
                        analysis.PublicId, analysis.AnalysisType, now, ct);
                    if (planned.IsFailed)
                    {
                        return planned;
                    }

                    var saved = await UnitOfWork.SaveChangesAsync(ct);
                    return saved.IsFailed ? Result.Fail(saved.Errors) : Result.Ok();
                },
                cancellationToken: cancellationToken);
            if (redelivered.IsFailed)
            {
                return Result.Fail<RecoverFileAnalysesResultDto>(redelivered.Errors);
            }

            redeliveredCount++;
        }

        var timedOutCount = 0;
        foreach (var analysisType in Enum.GetValues<FileAnalysisType>())
        {
            var executor = Settings.Executors[analysisType];
            var timedOut = await MaintenanceReader.ReadTimedOutAsync(
                analysisType,
                now - executor.Timeout - maintenance.GracePeriod,
                maintenance.BatchSize,
                cancellationToken);
            if (timedOut.IsFailed)
            {
                return Result.Fail<RecoverFileAnalysesResultDto>(timedOut.Errors);
            }

            foreach (var analysis in timedOut.Value)
            {
                var failed = await TransactionExecutor.ExecuteAsync(
                    ct => FailTimedOutAsync(analysis, now, ct),
                    cancellationToken: cancellationToken);
                if (failed.IsFailed)
                {
                    if (FileAnalysisExecutionPolicy.HasCode(failed.Errors, ErrorCodes.Common.PreconditionFailed))
                    {
                        continue;
                    }

                    return Result.Fail<RecoverFileAnalysesResultDto>(failed.Errors);
                }

                timedOutCount++;
            }
        }

        var unplanned = await MaintenanceReader.ReadUnplannedFilePublicIdsAsync(
            now - maintenance.UnplannedFileLookback,
            now - maintenance.GracePeriod,
            maintenance.BatchSize,
            cancellationToken);
        if (unplanned.IsFailed)
        {
            return Result.Fail<RecoverFileAnalysesResultDto>(unplanned.Errors);
        }

        var replannedFileCount = 0;
        foreach (var filePublicId in unplanned.Value)
        {
            var planned = await Planner.ExecuteAsync(new PlanFileAnalysesCommand(filePublicId), cancellationToken);
            if (planned.IsFailed)
            {
                return Result.Fail<RecoverFileAnalysesResultDto>(planned.Errors);
            }

            if (planned.Value.PlannedTypes.Any())
            {
                replannedFileCount++;
            }
        }

        return Result.Ok(new RecoverFileAnalysesResultDto(redeliveredCount, timedOutCount, replannedFileCount));
    }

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

        var outcome = await EventWriter.AddOutcomeAsync(
            analysis.PublicId, analysis.AnalysisType, FileAnalysisStatus.Failed,
            ErrorCodes.FileAnalysis.Timeout, cancellationToken);
        if (outcome.IsFailed)
        {
            return outcome;
        }

        var failureSaved = await UnitOfWork.SaveChangesAsync(cancellationToken);
        if (failureSaved.IsFailed)
        {
            return Result.Fail(failureSaved.Errors);
        }

        var retryScheduled = false;
        if (FileAnalysisExecutionPolicy.CanRetry(analysis, ErrorCodes.FileAnalysis.Timeout, Settings))
        {
            var retry = analysis.ScheduleRetry(now);
            if (retry.IsSuccess)
            {
                var added = await AnalysisWriter.AddAsync(retry.Value, cancellationToken);
                if (added.IsFailed)
                {
                    return added;
                }

                var availableAt = FileAnalysisExecutionPolicy.RetryAvailableAt(now, analysis.Attempt, Settings.Retry);
                var planned = await EventWriter.AddPlannedAsync(
                    retry.Value.PublicId, retry.Value.AnalysisType, availableAt, cancellationToken);
                if (planned.IsFailed)
                {
                    return planned;
                }

                retryScheduled = true;
            }
        }

        if (!retryScheduled && analysis.AnalysisType == FileAnalysisType.MalwareScan)
        {
            var applied = await new ApplyMalwareScanResultStep(FileAccessReader, FileWriter, ScanEventWriter, now)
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
