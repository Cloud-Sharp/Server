using System.Text.Json;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.Abstractions.Processing;
using CloudSharp.Core.Abstractions.Storage;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using CloudSharp.Core.UseCases.FileAnalyses.MalwareScanCompletions;
using CloudSharp.Core.UseCases.FileAnalyses.MetadataCompletions;
using FluentResults;

namespace CloudSharp.Core.UseCases.FileAnalyses.Execution;

public sealed class ExecuteFileAnalysisUseCase : IUseCase<ExecuteFileAnalysisCommand, ExecuteFileAnalysisResultDto>
{
    private IFileAnalysisReader AnalysisReader { get; } = null!;
    private IFileAccessReader FileAccessReader { get; } = null!;
    private IFileAnalysisWriter AnalysisWriter { get; } = null!;
    private IFileWriter FileWriter { get; } = null!;
    private IFileAnalysisResultPointerWriter ResultPointerWriter { get; } = null!;
    private IFileAnalysisAutoTagReader AutoTagReader { get; } = null!;
    private ITagWriter TagWriter { get; } = null!;
    private IFileTagReader FileTagReader { get; } = null!;
    private IFileTagWriter FileTagWriter { get; } = null!;
    private IFileAnalysisEventWriter EventWriter { get; } = null!;
    private IFileScanEventWriter ScanEventWriter { get; } = null!;
    private ITagCreatedEventWriter TagCreatedEventWriter { get; } = null!;
    private IFileTagsChangedEventWriter TagsChangedEventWriter { get; } = null!;
    private IMalwareScanner MalwareScanner { get; } = null!;
    private IMetadataExtractor MetadataExtractor { get; } = null!;
    private IThumbnailGenerator ThumbnailGenerator { get; } = null!;
    private IFileAnalysisPreviewKindSelector PreviewKindSelector { get; } = null!;
    private IFileAnalysisAutoTagColorSelector AutoTagColorSelector { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; } = null!;
    private FileAnalysisWorkerSettings Settings { get; } = null!;

    public ExecuteFileAnalysisUseCase() { }

    internal ExecuteFileAnalysisUseCase(
        IFileAnalysisReader analysisReader,
        IFileAccessReader fileAccessReader,
        IFileAnalysisWriter analysisWriter,
        IFileWriter fileWriter,
        IFileAnalysisResultPointerWriter resultPointerWriter,
        IFileAnalysisAutoTagReader autoTagReader,
        ITagWriter tagWriter,
        IFileTagReader fileTagReader,
        IFileTagWriter fileTagWriter,
        IFileAnalysisEventWriter eventWriter,
        IFileScanEventWriter scanEventWriter,
        ITagCreatedEventWriter tagCreatedEventWriter,
        IFileTagsChangedEventWriter tagsChangedEventWriter,
        IMalwareScanner malwareScanner,
        IMetadataExtractor metadataExtractor,
        IThumbnailGenerator thumbnailGenerator,
        IFileAnalysisPreviewKindSelector previewKindSelector,
        IFileAnalysisAutoTagColorSelector autoTagColorSelector,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock,
        FileAnalysisWorkerSettings settings)
    {
        AnalysisReader = analysisReader;
        FileAccessReader = fileAccessReader;
        AnalysisWriter = analysisWriter;
        FileWriter = fileWriter;
        ResultPointerWriter = resultPointerWriter;
        AutoTagReader = autoTagReader;
        TagWriter = tagWriter;
        FileTagReader = fileTagReader;
        FileTagWriter = fileTagWriter;
        EventWriter = eventWriter;
        ScanEventWriter = scanEventWriter;
        TagCreatedEventWriter = tagCreatedEventWriter;
        TagsChangedEventWriter = tagsChangedEventWriter;
        MalwareScanner = malwareScanner;
        MetadataExtractor = metadataExtractor;
        ThumbnailGenerator = thumbnailGenerator;
        PreviewKindSelector = previewKindSelector;
        AutoTagColorSelector = autoTagColorSelector;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
        Settings = settings;
    }

    public async Task<Result<ExecuteFileAnalysisResultDto>> ExecuteAsync(
        ExecuteFileAnalysisCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new ExecuteFileAnalysisCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<ExecuteFileAnalysisResultDto>();
        }

        if (AnalysisReader is null || FileAccessReader is null || AnalysisWriter is null || FileWriter is null
            || ResultPointerWriter is null || AutoTagReader is null || TagWriter is null || FileTagReader is null
            || FileTagWriter is null || EventWriter is null || ScanEventWriter is null || TagCreatedEventWriter is null
            || TagsChangedEventWriter is null || MalwareScanner is null || MetadataExtractor is null
            || ThumbnailGenerator is null || PreviewKindSelector is null || AutoTagColorSelector is null
            || UnitOfWork is null || TransactionExecutor is null || Clock is null || Settings is null)
        {
            return Result.Fail<ExecuteFileAnalysisResultDto>(CommonError.DependencyUnavailable());
        }

        var read = await AnalysisReader.ReadAsync(command.AnalysisPublicId, cancellationToken);
        if (read.IsFailed)
        {
            return Result.Fail<ExecuteFileAnalysisResultDto>(read.Errors);
        }

        if (read.Value?.Analysis is not { } observed)
        {
            return Result.Ok(new ExecuteFileAnalysisResultDto(null, null, false, null));
        }

        if (observed.Status is FileAnalysisStatus.Completed or FileAnalysisStatus.Partial or FileAnalysisStatus.Failed
            || observed.Status == FileAnalysisStatus.Processing && observed.JobId != command.JobId)
        {
            return Result.Ok(Stored(observed));
        }

        FileAnalysis processing;
        FileAccessReadSnapshot target;
        if (observed.Status == FileAnalysisStatus.Pending)
        {
            var claim = await TransactionExecutor.ExecuteAsync(
                ct => ClaimAsync(observed, command.JobId, ct),
                cancellationToken: cancellationToken);
            if (claim.IsFailed)
            {
                if (!FileAnalysisExecutionPolicy.HasCode(claim.Errors, ErrorCodes.Common.PreconditionFailed))
                {
                    return Result.Fail<ExecuteFileAnalysisResultDto>(claim.Errors);
                }

                var latest = await AnalysisReader.ReadAsync(command.AnalysisPublicId, cancellationToken);
                return latest.IsFailed
                    ? Result.Fail<ExecuteFileAnalysisResultDto>(latest.Errors)
                    : Result.Ok(Stored(latest.Value?.Analysis));
            }

            if (claim.Value.UnavailableOutcome is { } unavailableOutcome)
            {
                return Result.Ok(unavailableOutcome);
            }

            processing = claim.Value.Analysis;
            target = claim.Value.Target!;
        }
        else if (observed.Status == FileAnalysisStatus.Processing)
        {
            processing = observed;
            var targetRead = await FileAccessReader.FindByIdAsync(observed.FileId, cancellationToken);
            if (targetRead.IsFailed)
            {
                return Result.Fail<ExecuteFileAnalysisResultDto>(targetRead.Errors);
            }

            if (targetRead.Value is not { } currentTarget || IsUnavailable(currentTarget))
            {
                return await TransactionExecutor.ExecuteAsync(
                    ct => FailUnavailableAsync(observed, ct),
                    cancellationToken: cancellationToken);
            }

            target = currentTarget;
        }
        else
        {
            return Result.Fail<ExecuteFileAnalysisResultDto>(
                new ContentError(ErrorCodes.FileAnalysis.InvalidState, "The analysis state cannot be executed."));
        }

        var output = await ProcessAsync(processing, target, cancellationToken);
        if (output.IsFailed)
        {
            return Result.Fail<ExecuteFileAnalysisResultDto>(output.Errors);
        }

        return await ApplyWithRetriesAsync(command, output.Value, cancellationToken);
    }

    private async Task<Result<ClaimResult>> ClaimAsync(
        FileAnalysis observed,
        Guid jobId,
        CancellationToken cancellationToken)
    {
        var target = await FileAccessReader.FindByIdAsync(observed.FileId, cancellationToken);
        if (target.IsFailed)
        {
            return Result.Fail<ClaimResult>(target.Errors);
        }

        var now = Clock.UtcNow;
        var expectedJobId = observed.JobId;
        var started = observed.Start(jobId, now);
        if (started.IsFailed)
        {
            return Result.Fail<ClaimResult>(started.Errors);
        }

        if (target.Value is not { } access || IsUnavailable(access))
        {
            var failed = observed.Fail(ErrorCodes.FileAnalysis.TargetUnavailable, now);
            if (failed.IsFailed)
            {
                return Result.Fail<ClaimResult>(failed.Errors);
            }

            var updated = await AnalysisWriter.UpdateAsync(
                observed, FileAnalysisStatus.Pending, expectedJobId, cancellationToken);
            if (updated.IsFailed)
            {
                return Result.Fail<ClaimResult>(updated.Errors);
            }

            var outcome = await EventWriter.AddOutcomeAsync(
                observed.PublicId, observed.AnalysisType, FileAnalysisStatus.Failed,
                ErrorCodes.FileAnalysis.TargetUnavailable, cancellationToken);
            if (outcome.IsFailed)
            {
                return Result.Fail<ClaimResult>(outcome.Errors);
            }

            var savedFailure = await UnitOfWork.SaveChangesAsync(cancellationToken);
            if (savedFailure.IsFailed)
            {
                return Result.Fail<ClaimResult>(savedFailure.Errors);
            }

            return Result.Ok(new ClaimResult(observed, null,
                new ExecuteFileAnalysisResultDto(
                    FileAnalysisStatus.Failed, ErrorCodes.FileAnalysis.TargetUnavailable, false,
                    ErrorCodes.FileAnalysis.TargetUnavailable)));
        }

        var claimed = await AnalysisWriter.UpdateAsync(
            observed, FileAnalysisStatus.Pending, expectedJobId, cancellationToken);
        if (claimed.IsFailed)
        {
            return Result.Fail<ClaimResult>(claimed.Errors);
        }

        var saved = await UnitOfWork.SaveChangesAsync(cancellationToken);
        return saved.IsFailed
            ? Result.Fail<ClaimResult>(saved.Errors)
            : Result.Ok(new ClaimResult(observed, access, null));
    }

    private async Task<Result<ExecuteFileAnalysisResultDto>> FailUnavailableAsync(
        FileAnalysis observed,
        CancellationToken cancellationToken)
    {
        var failed = observed.Fail(ErrorCodes.FileAnalysis.TargetUnavailable, Clock.UtcNow);
        if (failed.IsFailed)
        {
            return Result.Fail<ExecuteFileAnalysisResultDto>(failed.Errors);
        }

        var updated = await AnalysisWriter.UpdateAsync(
            observed, FileAnalysisStatus.Processing, observed.JobId, cancellationToken);
        if (updated.IsFailed)
        {
            return Result.Fail<ExecuteFileAnalysisResultDto>(updated.Errors);
        }

        var outcome = await EventWriter.AddOutcomeAsync(
            observed.PublicId, observed.AnalysisType, FileAnalysisStatus.Failed,
            ErrorCodes.FileAnalysis.TargetUnavailable, cancellationToken);
        if (outcome.IsFailed)
        {
            return Result.Fail<ExecuteFileAnalysisResultDto>(outcome.Errors);
        }

        var saved = await UnitOfWork.SaveChangesAsync(cancellationToken);
        return saved.IsFailed
            ? Result.Fail<ExecuteFileAnalysisResultDto>(saved.Errors)
            : Result.Ok(new ExecuteFileAnalysisResultDto(
                FileAnalysisStatus.Failed, ErrorCodes.FileAnalysis.TargetUnavailable, false,
                ErrorCodes.FileAnalysis.TargetUnavailable));
    }

    private async Task<Result<ExecutionOutput>> ProcessAsync(
        FileAnalysis analysis,
        FileAccessReadSnapshot target,
        CancellationToken cancellationToken)
    {
        var file = target.File;
        var source = new FileStorageReference(file.StorageProvider, file.StorageObjectKey);
        var timeout = Settings.Executors[analysis.AnalysisType].Timeout;
        switch (analysis.AnalysisType)
        {
            case FileAnalysisType.MalwareScan:
            {
                var result = await MalwareScanner.ScanAsync(source, timeout, cancellationToken);
                if (result.IsFailed)
                {
                    return Result.Ok(ExecutionOutput.Failure(
                        FileAnalysisExecutionPolicy.ErrorCode(result.Errors)));
                }

                var value = result.Value;
                var values = new Dictionary<string, object?> { ["verdict"] = value.Verdict.ToString().ToUpperInvariant() };
                if (value.Signature is not null)
                {
                    values["signature"] = value.Signature;
                }

                return Result.Ok(ExecutionOutput.Success(
                    Serialize(values), value.WarningCode, malwareScan: value));
            }
            case FileAnalysisType.Metadata:
            {
                var result = await MetadataExtractor.ExtractAsync(source, timeout, cancellationToken);
                if (result.IsFailed)
                {
                    return Result.Ok(ExecutionOutput.Failure(
                        FileAnalysisExecutionPolicy.ErrorCode(result.Errors)));
                }

                var value = result.Value;
                var previewKind = PreviewKindSelector.Select(value);
                var values = new Dictionary<string, object?>
                {
                    ["magikaGroup"] = value.Group,
                    ["previewKind"] = previewKind,
                };
                AddIfPresent(values, "magikaLabel", value.Label);
                AddIfPresent(values, "magikaMimeType", value.MimeType);
                AddIfPresent(values, "magikaScore", value.Score);
                return Result.Ok(ExecutionOutput.Success(
                    Serialize(values), value.WarningCode, metadata: value, previewKind: previewKind));
            }
            case FileAnalysisType.Thumbnail:
            {
                var preview = await ReadThumbnailPreviewKindAsync(analysis.FileId, cancellationToken);
                if (preview.IsFailed)
                {
                    return Result.Fail<ExecutionOutput>(preview.Errors);
                }

                if (preview.Value is not { } previewKind)
                {
                    return Result.Ok(ExecutionOutput.Failure(ErrorCodes.FileAnalysis.Unsupported));
                }

                var result = await ThumbnailGenerator.GenerateAsync(
                    source, file.PublicId, analysis.PublicId, previewKind, timeout, cancellationToken);
                if (result.IsFailed)
                {
                    return Result.Ok(ExecutionOutput.Failure(
                        FileAnalysisExecutionPolicy.ErrorCode(result.Errors)));
                }

                var value = result.Value;
                var values = new Dictionary<string, object?> { ["storageObjectKey"] = value.StorageObjectKey };
                AddIfPresent(values, "contentType", value.ContentType);
                AddIfPresent(values, "width", value.Width);
                AddIfPresent(values, "height", value.Height);
                AddIfPresent(values, "sizeBytes", value.SizeBytes);
                return Result.Ok(ExecutionOutput.Success(
                    Serialize(values), value.WarningCode, thumbnail: value));
            }
            default:
                return Result.Ok(ExecutionOutput.Failure(ErrorCodes.FileAnalysis.Unsupported));
        }
    }

    private async Task<Result<string?>> ReadThumbnailPreviewKindAsync(
        long fileId,
        CancellationToken cancellationToken)
    {
        var latest = await AnalysisReader.FindLatestAsync(fileId, FileAnalysisType.Metadata, cancellationToken);
        if (latest.IsFailed)
        {
            return Result.Fail<string?>(latest.Errors);
        }

        if (latest.Value?.ResultJson is not { } json)
        {
            return Result.Ok<string?>(null);
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("previewKind", out var value)
                || value.ValueKind != JsonValueKind.String
                || value.GetString() is not { } previewKind
                || previewKind is not ("IMAGE" or "VIDEO"))
            {
                return Result.Ok<string?>(null);
            }

            return Result.Ok<string?>(previewKind);
        }
        catch (JsonException)
        {
            return Result.Ok<string?>(null);
        }
        catch (InvalidOperationException)
        {
            return Result.Ok<string?>(null);
        }
    }

    private async Task<Result<ExecuteFileAnalysisResultDto>> ApplyWithRetriesAsync(
        ExecuteFileAnalysisCommand command,
        ExecutionOutput output,
        CancellationToken cancellationToken)
    {
        FileAnalysis? preloaded = null;
        for (var attempt = 0; ; attempt++)
        {
            var applied = await TransactionExecutor.ExecuteAsync(
                ct => ApplyOnceAsync(command, output, ct, preloaded),
                cancellationToken: cancellationToken);
            if (applied.IsSuccess)
            {
                if (applied.Value.AssetKeyToDelete is { } assetKey)
                {
                    await ThumbnailGenerator.DeleteAsync(assetKey, cancellationToken);
                }

                return Result.Ok(applied.Value.Outcome);
            }

            if (attempt >= Settings.ResultWriteRetryCount || !IsResultWriteConflict(applied.Errors))
            {
                return Result.Fail<ExecuteFileAnalysisResultDto>(applied.Errors);
            }

            var latest = await AnalysisReader.ReadAsync(command.AnalysisPublicId, cancellationToken);
            if (latest.IsFailed)
            {
                return Result.Fail<ExecuteFileAnalysisResultDto>(latest.Errors);
            }

            var current = latest.Value?.Analysis;
            if (current is null || current.Status != FileAnalysisStatus.Processing || current.JobId != command.JobId)
            {
                if (output.Thumbnail is not null && current?.Status == FileAnalysisStatus.Failed)
                {
                    await ThumbnailGenerator.DeleteAsync(output.Thumbnail.StorageObjectKey, cancellationToken);
                }

                return Result.Ok(Stored(current));
            }

            preloaded = current;
        }
    }

    private async Task<Result<ApplicationResult>> ApplyOnceAsync(
        ExecuteFileAnalysisCommand command,
        ExecutionOutput output,
        CancellationToken cancellationToken,
        FileAnalysis? preloaded)
    {
        FileAnalysis? current = preloaded;
        if (current is null)
        {
            var read = await AnalysisReader.ReadAsync(command.AnalysisPublicId, cancellationToken);
            if (read.IsFailed)
            {
                return Result.Fail<ApplicationResult>(read.Errors);
            }

            current = read.Value?.Analysis;
        }
        if (current is null
            || current.Status != FileAnalysisStatus.Processing
            || current.JobId != command.JobId)
        {
            var stored = Stored(current);
            var cleanup = output.Thumbnail is not null
                && current?.Status == FileAnalysisStatus.Failed
                ? output.Thumbnail.StorageObjectKey
                : null;
            return Result.Ok(new ApplicationResult(stored, cleanup));
        }

        var analysis = current;
        if (output.ErrorCode is { } errorCode)
        {
            return await RecordFailureAsync(analysis, errorCode, cancellationToken);
        }

        FileAccessReadSnapshot? target = null;
        if (analysis.AnalysisType is FileAnalysisType.Metadata or FileAnalysisType.Thumbnail)
        {
            var targetRead = await FileAccessReader.FindByIdAsync(analysis.FileId, cancellationToken);
            if (targetRead.IsFailed)
            {
                return Result.Fail<ApplicationResult>(targetRead.Errors);
            }

            target = targetRead.Value;
        }

        var now = Clock.UtcNow;
        if (analysis.AnalysisType == FileAnalysisType.Thumbnail
            && (target is null || IsUnavailable(target)))
        {
            return await RecordThumbnailUnavailableAsync(analysis, output, now, cancellationToken);
        }

        var completed = output.WarningCode is null
            ? analysis.Complete(output.ResultJson, now)
            : analysis.CompletePartial(output.ResultJson, output.WarningCode, now);
        if (completed.IsFailed)
        {
            return await RecordFailureAsync(analysis, ErrorCodes.FileAnalysis.SchemaInvalid, cancellationToken);
        }

        var updated = await AnalysisWriter.UpdateAsync(
            analysis, FileAnalysisStatus.Processing, command.JobId, cancellationToken);
        if (updated.IsFailed)
        {
            return Result.Fail<ApplicationResult>(updated.Errors);
        }

        Result applied;
        switch (analysis.AnalysisType)
        {
            case FileAnalysisType.MalwareScan:
                applied = await ApplyMalwareResultAsync(analysis, output, now, cancellationToken);
                break;
            case FileAnalysisType.Metadata:
                applied = target is not null && !IsUnavailable(target)
                    ? await ApplyMetadataResultAsync(analysis, target, output, now, cancellationToken)
                    : Result.Ok();
                break;
            case FileAnalysisType.Thumbnail:
            {
                var pointer = await ResultPointerWriter.TryAdvanceAsync(analysis, cancellationToken);
                applied = pointer.IsFailed ? Result.Fail(pointer.Errors) : Result.Ok();
                break;
            }
            default:
                applied = Result.Fail(new ContentError(
                    ErrorCodes.FileAnalysis.InvalidState, "The analysis type is unsupported."));
                break;
        }

        if (applied.IsFailed)
        {
            return Result.Fail<ApplicationResult>(applied.Errors);
        }

        var outcome = await EventWriter.AddOutcomeAsync(
            analysis.PublicId, analysis.AnalysisType, analysis.Status, analysis.ErrorCode, cancellationToken);
        if (outcome.IsFailed)
        {
            return Result.Fail<ApplicationResult>(outcome.Errors);
        }

        var saved = await UnitOfWork.SaveChangesAsync(cancellationToken);
        return saved.IsFailed
            ? Result.Fail<ApplicationResult>(saved.Errors)
            : Result.Ok(new ApplicationResult(
                new ExecuteFileAnalysisResultDto(analysis.Status, analysis.ErrorCode, false, null), null));
    }

    private async Task<Result<ApplicationResult>> RecordFailureAsync(
        FileAnalysis analysis,
        string errorCode,
        CancellationToken cancellationToken)
    {
        var now = Clock.UtcNow;
        var failed = analysis.Fail(errorCode, now);
        if (failed.IsFailed)
        {
            return Result.Fail<ApplicationResult>(failed.Errors);
        }

        var updated = await AnalysisWriter.UpdateAsync(
            analysis, FileAnalysisStatus.Processing, analysis.JobId, cancellationToken);
        if (updated.IsFailed)
        {
            return Result.Fail<ApplicationResult>(updated.Errors);
        }

        var outcome = await EventWriter.AddOutcomeAsync(
            analysis.PublicId, analysis.AnalysisType, FileAnalysisStatus.Failed, errorCode, cancellationToken);
        if (outcome.IsFailed)
        {
            return Result.Fail<ApplicationResult>(outcome.Errors);
        }

        var retryScheduled = false;
        if (FileAnalysisExecutionPolicy.CanRetry(analysis, errorCode, Settings))
        {
            var retry = analysis.ScheduleRetry(now);
            if (retry.IsSuccess)
            {
                var added = await AnalysisWriter.AddAsync(retry.Value, cancellationToken);
                if (added.IsFailed)
                {
                    return Result.Fail<ApplicationResult>(added.Errors);
                }

                var availableAt = FileAnalysisExecutionPolicy.RetryAvailableAt(now, analysis.Attempt, Settings.Retry);
                var planned = await EventWriter.AddPlannedAsync(
                    retry.Value.PublicId, retry.Value.AnalysisType, availableAt, cancellationToken);
                if (planned.IsFailed)
                {
                    return Result.Fail<ApplicationResult>(planned.Errors);
                }

                retryScheduled = true;
            }
        }

        if (!retryScheduled && analysis.AnalysisType == FileAnalysisType.MalwareScan
            && errorCode is not (ErrorCodes.FileAnalysis.TargetUnavailable or ErrorCodes.FileAnalysis.ScanDisabled))
        {
            var applied = await new ApplyMalwareScanResultStep(FileAccessReader, FileWriter, ScanEventWriter, now)
                .ExecuteAsync(analysis.FileId, FileScanStatus.Failed, cancellationToken);
            if (applied.IsFailed)
            {
                return Result.Fail<ApplicationResult>(applied.Errors);
            }
        }

        var saved = await UnitOfWork.SaveChangesAsync(cancellationToken);
        return saved.IsFailed
            ? Result.Fail<ApplicationResult>(saved.Errors)
            : Result.Ok(new ApplicationResult(
                new ExecuteFileAnalysisResultDto(FileAnalysisStatus.Failed, errorCode, retryScheduled, errorCode), null));
    }

    private async Task<Result<ApplicationResult>> RecordThumbnailUnavailableAsync(
        FileAnalysis analysis,
        ExecutionOutput output,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var failed = analysis.Fail(ErrorCodes.FileAnalysis.TargetUnavailable, now);
        if (failed.IsFailed)
        {
            return Result.Fail<ApplicationResult>(failed.Errors);
        }

        var updated = await AnalysisWriter.UpdateAsync(
            analysis, FileAnalysisStatus.Processing, analysis.JobId, cancellationToken);
        if (updated.IsFailed)
        {
            return Result.Fail<ApplicationResult>(updated.Errors);
        }

        var outcome = await EventWriter.AddOutcomeAsync(
            analysis.PublicId, analysis.AnalysisType, FileAnalysisStatus.Failed,
            ErrorCodes.FileAnalysis.TargetUnavailable, cancellationToken);
        if (outcome.IsFailed)
        {
            return Result.Fail<ApplicationResult>(outcome.Errors);
        }

        var saved = await UnitOfWork.SaveChangesAsync(cancellationToken);
        return saved.IsFailed
            ? Result.Fail<ApplicationResult>(saved.Errors)
            : Result.Ok(new ApplicationResult(
                new ExecuteFileAnalysisResultDto(
                    FileAnalysisStatus.Failed, ErrorCodes.FileAnalysis.TargetUnavailable, false,
                    ErrorCodes.FileAnalysis.TargetUnavailable),
                output.Thumbnail?.StorageObjectKey));
    }

    private async Task<Result> ApplyMalwareResultAsync(
        FileAnalysis analysis,
        ExecutionOutput output,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var verdict = output.MalwareScan!.Verdict;
        var outcome = verdict == MalwareScanVerdict.Malicious
            ? FileScanStatus.Malicious
            : analysis.Status == FileAnalysisStatus.Partial
                ? FileScanStatus.Failed
                : FileScanStatus.Passed;
        return await new ApplyMalwareScanResultStep(FileAccessReader, FileWriter, ScanEventWriter, now)
            .ExecuteAsync(analysis.FileId, outcome, cancellationToken);
    }

    private async Task<Result> ApplyMetadataResultAsync(
        FileAnalysis analysis,
        FileAccessReadSnapshot target,
        ExecutionOutput output,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var pointer = await ResultPointerWriter.TryAdvanceAsync(analysis, cancellationToken);
        if (pointer.IsFailed)
        {
            return Result.Fail(pointer.Errors);
        }

        if (!pointer.Value.Updated)
        {
            return Result.Ok();
        }

        if (pointer.Value.PreviousPointerWasEmpty)
        {
            var tagged = await new ApplyAutoTagsStep(
                    target.File, now, AutoTagReader, TagWriter, FileTagReader, FileTagWriter,
                    TagCreatedEventWriter, TagsChangedEventWriter, FileWriter, AutoTagColorSelector, UnitOfWork)
                .ExecuteAsync(analysis.FileId, output.Metadata!.Group, cancellationToken);
            if (tagged.IsFailed)
            {
                return tagged;
            }
        }

        if (output.PreviewKind is not ("IMAGE" or "VIDEO"))
        {
            return Result.Ok();
        }

        var existing = await AnalysisReader.FindLatestAsync(
            analysis.FileId, FileAnalysisType.Thumbnail, cancellationToken);
        if (existing.IsFailed)
        {
            return Result.Fail(existing.Errors);
        }

        if (existing.Value is not null)
        {
            return Result.Ok();
        }

        var executor = Settings.Executors[FileAnalysisType.Thumbnail];
        var thumbnail = FileAnalysis.Create(
            analysis.FileId, analysis.SpaceId, analysis.MountId, FileAnalysisType.Thumbnail,
            executor.SchemaVersion, now, provider: executor.Provider, modelVersion: executor.ModelVersion);
        if (thumbnail.IsFailed)
        {
            return Result.Fail(thumbnail.Errors);
        }

        var added = await AnalysisWriter.AddAsync(thumbnail.Value, cancellationToken);
        return added.IsFailed
            ? added
            : await EventWriter.AddPlannedAsync(
                thumbnail.Value.PublicId, FileAnalysisType.Thumbnail, now, cancellationToken);
    }

    private static bool IsUnavailable(FileAccessReadSnapshot target) =>
        target.File.LifecycleStatus is ContentLifecycleStatus.Purging or ContentLifecycleStatus.Purged
        || target.SpaceStatus is SpaceStatus.Deleting or SpaceStatus.Deleted;

    private static bool IsResultWriteConflict(IEnumerable<IError> errors) =>
        FileAnalysisExecutionPolicy.HasCode(errors, ErrorCodes.Common.PreconditionFailed)
        || FileAnalysisExecutionPolicy.HasCode(errors, ErrorCodes.Tag.NameConflict)
        || FileAnalysisExecutionPolicy.HasCode(errors, ErrorCodes.Tag.AutoTagKeyConflict)
        || FileAnalysisExecutionPolicy.HasCode(errors, ErrorCodes.Tag.FileTagConflict);

    private static ExecuteFileAnalysisResultDto Stored(FileAnalysis? analysis) =>
        new(analysis?.Status, analysis?.ErrorCode, false, null);

    private static string Serialize(IReadOnlyDictionary<string, object?> values) =>
        JsonSerializer.Serialize(values);

    private static void AddIfPresent(Dictionary<string, object?> values, string key, object? value)
    {
        if (value is not null)
        {
            values[key] = value;
        }
    }

    private sealed record ClaimResult(
        FileAnalysis Analysis,
        FileAccessReadSnapshot? Target,
        ExecuteFileAnalysisResultDto? UnavailableOutcome);

    private sealed record ExecutionOutput(
        string? ResultJson,
        string? WarningCode,
        string? ErrorCode,
        MalwareScanResult? MalwareScan,
        MetadataExtractionResult? Metadata,
        ThumbnailGenerationResult? Thumbnail,
        string? PreviewKind)
    {
        internal static ExecutionOutput Failure(string errorCode) =>
            new(null, null, errorCode, null, null, null, null);

        internal static ExecutionOutput Success(
            string resultJson,
            string? warningCode,
            MalwareScanResult? malwareScan = null,
            MetadataExtractionResult? metadata = null,
            ThumbnailGenerationResult? thumbnail = null,
            string? previewKind = null) =>
            new(resultJson, warningCode, null, malwareScan, metadata, thumbnail, previewKind);
    }

    private sealed record ApplicationResult(ExecuteFileAnalysisResultDto Outcome, string? AssetKeyToDelete);
}

internal static class FileAnalysisExecutionPolicy
{
    internal static bool HasCode(IEnumerable<IError> errors, string code) =>
        errors.Any(error => error.Metadata.TryGetValue(CloudSharpError.ErrorCodeMetadataKey, out var value)
            && Equals(value, code));

    internal static string ErrorCode(IEnumerable<IError> errors) =>
        errors.Select(error => error.Metadata.TryGetValue(CloudSharpError.ErrorCodeMetadataKey, out var value)
                ? value as string
                : null)
            .FirstOrDefault(code => !string.IsNullOrWhiteSpace(code))
            ?? ErrorCodes.FileAnalysis.ProviderFailed;

    internal static bool CanRetry(FileAnalysis analysis, string errorCode, FileAnalysisWorkerSettings settings) =>
        errorCode is ErrorCodes.FileAnalysis.ProviderFailed or ErrorCodes.FileAnalysis.Timeout
        && analysis.Attempt < settings.Executors[analysis.AnalysisType].MaxAttempts;

    internal static DateTimeOffset RetryAvailableAt(
        DateTimeOffset now,
        int attempt,
        FileAnalysisRetrySettings settings)
    {
        var maximumTicks = Math.Max(0, settings.MaximumBackoff.Ticks);
        var exponent = Math.Min(Math.Max(0, attempt - 2), 62);
        var baseTicks = Math.Min(maximumTicks, settings.InitialBackoff.Ticks * Math.Pow(2, exponent));
        var jitterTicks = settings.Jitter.Ticks <= 0
            ? 0
            : (long)(Random.Shared.NextDouble() * settings.Jitter.Ticks);
        var delayTicks = Math.Min(maximumTicks, baseTicks + jitterTicks);
        return now + TimeSpan.FromTicks((long)delayTicks);
    }
}
