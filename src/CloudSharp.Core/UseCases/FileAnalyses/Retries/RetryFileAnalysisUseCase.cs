using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Actors;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using CloudSharp.Core.UseCases.FileAnalyses.Execution;
using CloudSharp.Core.UseCases.FileAnalyses.MalwareRescanPlanning;
using FluentResults;
using ContentFile = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.UseCases.FileAnalyses.Retries;

public sealed class RetryFileAnalysisUseCase : IUseCase<RetryFileAnalysisCommand, FileAnalysisDto>
{
    private IFileAnalysisReader AnalysisReader { get; } = null!;
    private IFileAccessReader FileAccessReader { get; } = null!;
    private IMalwareScanPolicyReader ScanPolicyReader { get; } = null!;
    private IFileAnalysisWriter AnalysisWriter { get; } = null!;
    private IFileWriter FileWriter { get; } = null!;
    private IFileAnalysisEventWriter EventWriter { get; } = null!;
    private IFileAnalysisAuditWriter AuditWriter { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; } = null!;
    private FileAnalysisWorkerSettings Settings { get; } = null!;

    public RetryFileAnalysisUseCase() { }

    internal RetryFileAnalysisUseCase(
        IFileAnalysisReader analysisReader,
        IFileAccessReader fileAccessReader,
        IMalwareScanPolicyReader scanPolicyReader,
        IFileAnalysisWriter analysisWriter,
        IFileWriter fileWriter,
        IFileAnalysisEventWriter eventWriter,
        IFileAnalysisAuditWriter auditWriter,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock,
        FileAnalysisWorkerSettings settings)
    {
        AnalysisReader = analysisReader;
        FileAccessReader = fileAccessReader;
        ScanPolicyReader = scanPolicyReader;
        AnalysisWriter = analysisWriter;
        FileWriter = fileWriter;
        EventWriter = eventWriter;
        AuditWriter = auditWriter;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
        Settings = settings;
    }

    public async Task<Result<FileAnalysisDto>> ExecuteAsync(
        RetryFileAnalysisCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new RetryFileAnalysisCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<FileAnalysisDto>();
        }

        if (AnalysisReader is null || FileAccessReader is null || ScanPolicyReader is null
            || AnalysisWriter is null || FileWriter is null || EventWriter is null || AuditWriter is null
            || UnitOfWork is null || TransactionExecutor is null || Clock is null || Settings is null)
        {
            return Result.Fail<FileAnalysisDto>(CommonError.DependencyUnavailable());
        }

        var actor = command.Mount.Space.Actor
            ?? throw new InvalidOperationException("The authorized space context does not contain a verified actor.");
        for (var attemptNumber = 0; attemptNumber < 2; attemptNumber++)
        {
            var prepared = await PrepareAsync(command, cancellationToken);
            if (prepared.IsFailed)
            {
                return Result.Fail<FileAnalysisDto>(prepared.Errors);
            }

            var attempt = prepared.Value;
            var written = await TransactionExecutor.ExecuteAsync(
                ct => CommitAsync(command, actor, attempt, ct),
                cancellationToken: cancellationToken);
            if (written.IsSuccess)
            {
                return Result.Ok(ToDto(attempt));
            }

            if (attempt.Analysis.AnalysisType != FileAnalysisType.MalwareScan
                || !FileAnalysisExecutionPolicy.HasCode(written.Errors, ErrorCodes.Common.PreconditionFailed))
            {
                return Result.Fail<FileAnalysisDto>(written.Errors);
            }
        }

        return Result.Fail<FileAnalysisDto>(CommonError.RequestConflict());
    }

    private async Task<Result<RetryAttempt>> PrepareAsync(
        RetryFileAnalysisCommand command,
        CancellationToken cancellationToken)
    {
        var analysisResult = await AnalysisReader.ReadAsync(
            command.Mount.MountId,
            command.AnalysisPublicId,
            cancellationToken);
        if (analysisResult.IsFailed)
        {
            return Result.Fail<RetryAttempt>(analysisResult.Errors);
        }

        if (analysisResult.Value?.Analysis is not { } previous
            || previous.MountId != command.Mount.MountId
            || previous.SpaceId != command.Mount.Space.SpaceId)
        {
            return NotFound<RetryAttempt>();
        }

        var fileResult = await FileAccessReader.FindByIdAsync(previous.FileId, cancellationToken);
        if (fileResult.IsFailed)
        {
            return Result.Fail<RetryAttempt>(fileResult.Errors);
        }

        if (fileResult.Value is not { } access
            || access.File.Id != previous.FileId
            || access.File.MountId != command.Mount.MountId
            || access.File.SpaceId != command.Mount.Space.SpaceId
            || access.File.LifecycleStatus is ContentLifecycleStatus.Purging or ContentLifecycleStatus.Purged)
        {
            return NotFound<RetryAttempt>();
        }

        if (access.SpaceStatus is SpaceStatus.Deleting or SpaceStatus.Deleted)
        {
            return NotFound<RetryAttempt>();
        }

        if (access.SpaceStatus == SpaceStatus.Archived)
        {
            return Result.Fail<RetryAttempt>(new ContentError(ErrorCodes.Space.Archived, "Space is archived."));
        }

        if (access.MountStatus == MountStatus.Archived)
        {
            return Result.Fail<RetryAttempt>(new ContentError(ErrorCodes.Mount.Archived, "Mount is archived."));
        }

        var latestResult = await AnalysisReader.FindLatestAsync(
            previous.FileId,
            previous.AnalysisType,
            cancellationToken);
        if (latestResult.IsFailed)
        {
            return Result.Fail<RetryAttempt>(latestResult.Errors);
        }

        if (latestResult.Value is not { } latest
            || latest.PublicId != previous.PublicId
            || previous.Status is not (FileAnalysisStatus.Failed or FileAnalysisStatus.Partial)
            || previous.ErrorCode is ErrorCodes.FileAnalysis.ScanDisabled or ErrorCodes.FileAnalysis.TargetUnavailable
            || latest.ExecutionSequence == int.MaxValue)
        {
            return InvalidState<RetryAttempt>();
        }

        var file = access.File;
        if (previous.AnalysisType == FileAnalysisType.MalwareScan)
        {
            var policyResult = await ScanPolicyReader.ReadAsync(cancellationToken);
            if (policyResult.IsFailed)
            {
                return Result.Fail<RetryAttempt>(policyResult.Errors);
            }

            if (!policyResult.Value.Enabled)
            {
                return Result.Fail<RetryAttempt>(new ContentError(
                    ErrorCodes.FileAnalysis.ScanDisabled,
                    "Malware scanning is disabled."));
            }

            if (file.ScanStatus != FileScanStatus.Failed)
            {
                return Result.Fail<RetryAttempt>(new ContentError(
                    ErrorCodes.File.InvalidStatus,
                    "Only a technically failed scan can be rescanned."));
            }
        }

        var executor = Settings.Executors[previous.AnalysisType];
        var now = Clock.UtcNow;
        var created = FileAnalysis.Create(
            file.Id,
            file.SpaceId,
            file.MountId,
            previous.AnalysisType,
            executor.SchemaVersion,
            now,
            latest.ExecutionSequence + 1,
            provider: executor.Provider,
            modelVersion: executor.ModelVersion);
        if (created.IsFailed)
        {
            return Result.Fail<RetryAttempt>(created.Errors);
        }

        return Result.Ok(new RetryAttempt(previous.PublicId, file, file.Version, created.Value, now));
    }

    private async Task<Result> CommitAsync(
        RetryFileAnalysisCommand command,
        CurrentActor actor,
        RetryAttempt attempt,
        CancellationToken cancellationToken)
    {
        if (attempt.Analysis.AnalysisType == FileAnalysisType.MalwareScan)
        {
            var rescanned = await StartMalwareRescanStep.ExecuteAsync(
                attempt.File,
                attempt.ObservedFileVersion,
                attempt.Now,
                FileWriter,
                cancellationToken);
            if (rescanned.IsFailed)
            {
                return rescanned;
            }
        }

        var added = await AnalysisWriter.AddAsync(attempt.Analysis, cancellationToken);
        if (added.IsFailed)
        {
            return added;
        }

        var planned = await EventWriter.AddPlannedAsync(
            attempt.Analysis.PublicId,
            attempt.Analysis.AnalysisType,
            attempt.Now,
            cancellationToken);
        if (planned.IsFailed)
        {
            return planned;
        }

        var audited = await AuditWriter.RecordRetryAsync(
            new FileAnalysisRetryAudit(
                attempt.PreviousAnalysisPublicId,
                attempt.Analysis.PublicId,
                command.Mount.Space.SpaceId,
                command.Mount.Space.SpacePublicId,
                actor,
                Reason: null),
            cancellationToken);
        if (audited.IsFailed)
        {
            return audited;
        }

        var saved = await UnitOfWork.SaveChangesAsync(cancellationToken);
        return saved.IsFailed ? Result.Fail(saved.Errors) : Result.Ok();
    }

    private static FileAnalysisDto ToDto(RetryAttempt attempt)
    {
        var analysis = attempt.Analysis;
        return new FileAnalysisDto(
            analysis.PublicId,
            analysis.AnalysisType,
            analysis.Status,
            analysis.ErrorCode,
            analysis.Attempt,
            analysis.ExecutionSequence,
            attempt.File.PublicId,
            attempt.File.Name,
            analysis.CreatedAt,
            analysis.CompletedAt);
    }

    private static Result<T> NotFound<T>() => Result.Fail<T>(CommonError.ResourceNotFound());

    private static Result<T> InvalidState<T>() => Result.Fail<T>(new ContentError(
        ErrorCodes.FileAnalysis.InvalidState,
        "The analysis is not eligible for a manual retry."));

    private sealed record RetryAttempt(
        Guid PreviousAnalysisPublicId,
        ContentFile File,
        long ObservedFileVersion,
        FileAnalysis Analysis,
        DateTimeOffset Now);
}
