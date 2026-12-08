using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Abstractions.Persistence.Spaces;
using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Abstractions.Storage;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.UseCases.Trash.Dtos;
using FluentResults;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.UseCases.Trash.Processing;

/// <summary>
/// Worker가 전달받은 작업을 처리한다. 시도 수가 최대 시도 수에 이른 처리가 실패하면 작업을
/// <c>TRASH_RETRY_EXHAUSTED</c>로 기록하고, 결과에 원래 원인을 담는다.
/// </summary>
public sealed class ProcessTrashOperationUseCase
    : IUseCase<ProcessTrashOperationCommand, ProcessTrashOperationResultDto>
{
    private enum BatchStop
    {
        Advanced,
        Exhausted,
    }

    private readonly record struct BatchStep(BatchStop Stop, TrashOperationSnapshot? Change);

    private readonly record struct PurgeBatch(TrashOperationSnapshot Change, IReadOnlyList<File> Files);

    private ITrashOperationReader OperationReader { get; } = null!;
    private ITrashOperationWriter OperationWriter { get; } = null!;
    private ITrashTreeReader TreeReader { get; } = null!;
    private IFolderReader FolderReader { get; } = null!;
    private IFileReader FileReader { get; } = null!;
    private IFolderWriter FolderWriter { get; } = null!;
    private IFileWriter FileWriter { get; } = null!;
    private ITrashFileStorageDeleter StorageDeleter { get; } = null!;
    private ISpaceRepository SpaceRepository { get; } = null!;
    private ITrashOperationEventWriter EventWriter { get; } = null!;
    private IShareLinkRevoker ShareLinkRevoker { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; } = null!;
    private TimeSpan LeaseDuration { get; }
    private int MaxAttempts { get; }

    public ProcessTrashOperationUseCase() { }

    internal ProcessTrashOperationUseCase(
        ITrashOperationReader operationReader,
        ITrashOperationWriter operationWriter,
        ITrashTreeReader treeReader,
        IFolderReader folderReader,
        IFileReader fileReader,
        IFolderWriter folderWriter,
        IFileWriter fileWriter,
        ITrashFileStorageDeleter storageDeleter,
        ISpaceRepository spaceRepository,
        ITrashOperationEventWriter eventWriter,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock,
        TimeSpan leaseDuration,
        int maxAttempts,
        IShareLinkRevoker shareLinkRevoker)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxAttempts, 1);

        OperationReader = operationReader;
        OperationWriter = operationWriter;
        TreeReader = treeReader;
        FolderReader = folderReader;
        FileReader = fileReader;
        FolderWriter = folderWriter;
        FileWriter = fileWriter;
        StorageDeleter = storageDeleter;
        SpaceRepository = spaceRepository;
        EventWriter = eventWriter;
        ShareLinkRevoker = shareLinkRevoker;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
        LeaseDuration = leaseDuration;
        MaxAttempts = maxAttempts;
    }

    public async Task<Result<ProcessTrashOperationResultDto>> ExecuteAsync(
        ProcessTrashOperationCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new ProcessTrashOperationCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<ProcessTrashOperationResultDto>();
        }

        if (OperationReader is null || OperationWriter is null || TreeReader is null || FolderReader is null
            || FileReader is null || FolderWriter is null || FileWriter is null || StorageDeleter is null
            || SpaceRepository is null || EventWriter is null || ShareLinkRevoker is null || UnitOfWork is null
            || TransactionExecutor is null || Clock is null)
        {
            return Result.Fail<ProcessTrashOperationResultDto>(CommonError.DependencyUnavailable());
        }

        var readResult = await OperationReader.ReadAsync(command.OperationPublicId, cancellationToken);
        if (readResult.IsFailed)
        {
            return Result.Fail<ProcessTrashOperationResultDto>(readResult.Errors);
        }

        if (readResult.Value is not { } observed)
        {
            return Result.Fail<ProcessTrashOperationResultDto>(CommonError.ResourceNotFound());
        }

        var claimResult = await TransactionExecutor.ExecuteAsync(
            ct => ClaimAsync(observed, command.WorkerId, ct),
            cancellationToken: cancellationToken);
        if (claimResult.IsFailed)
        {
            return Result.Fail<ProcessTrashOperationResultDto>(claimResult.Errors);
        }

        if (claimResult.Value is not { } claimed)
        {
            return Result.Ok(Stopped(observed));
        }

        var rootResult = await TrashRequestSupport.ReadRootAsync(
            claimed.Target, claimed.MountId, FolderReader, FileReader, cancellationToken);
        if (rootResult.IsFailed)
        {
            return await FailAsync(claimed, FailureCodeOf(rootResult.Errors), cancellationToken);
        }

        if (rootResult.Value is not { } root || !MatchesRoot(claimed, root))
        {
            return await FailAsync(claimed, ErrorCodes.Trash.InvalidState, cancellationToken);
        }

        return claimed.OperationType switch
        {
            TrashOperationType.Trash => await ProcessTreeAsync(claimed, root, originalTrashOperationId: null, cancellationToken),
            TrashOperationType.Restore => await ProcessTreeAsync(claimed, root, root.TrashOperationId, cancellationToken),
            _ => await ProcessPurgeAsync(claimed, root, cancellationToken),
        };
    }

    private static ProcessTrashOperationResultDto Stopped(TrashOperationSnapshot operation) =>
        new(operation.Status, operation.LastErrorCode, null);

    private static bool MatchesRoot(TrashOperationSnapshot operation, TrashRootEntry root) =>
        operation.OperationType switch
        {
            TrashOperationType.Trash => root.Status == ContentLifecycleStatus.Trashing && root.TrashOperationId == operation.Id,
            TrashOperationType.Purge => root.Status == ContentLifecycleStatus.Purging && root.TrashOperationId == operation.Id,
            _ => root.Status == ContentLifecycleStatus.Restoring && root.TrashOperationId is not null,
        };

    /// <summary>도메인 불변 조건 위반은 상태 불일치로, 가용성 장애는 그대로 작업 오류 코드로 남긴다.</summary>
    private static string FailureCodeOf(IEnumerable<IError> errors) =>
        TrashUseCaseSupport.HasCode(errors, ErrorCodes.Common.DependencyUnavailable)
            ? ErrorCodes.Common.DependencyUnavailable
            : ErrorCodes.Trash.InvalidState;

    /// <summary>
    /// 앞선 하위 작업이 있으면 PENDING으로 두고, 가져갈 수 없으면(다른 Worker가 처리 중이거나 이미 끝남) 아무것도
    /// 바꾸지 않는다. lease가 끝난 작업은 이미 대기를 지났으므로 다시 확인하지 않는다.
    /// </summary>
    private async Task<Result<TrashOperationSnapshot?>> ClaimAsync(
        TrashOperationSnapshot observed,
        string workerId,
        CancellationToken cancellationToken)
    {
        if (observed.Status == TrashOperationStatus.Pending)
        {
            var earlierResult = await OperationReader!.HasEarlierUnfinishedDescendantAsync(observed, cancellationToken);
            if (earlierResult.IsFailed)
            {
                return Result.Fail<TrashOperationSnapshot?>(earlierResult.Errors);
            }

            if (earlierResult.Value)
            {
                return Result.Ok<TrashOperationSnapshot?>(null);
            }
        }

        var now = Clock!.UtcNow;
        var domain = observed.ToDomain();
        if (domain.Start(workerId, now + LeaseDuration, now).IsFailed)
        {
            return Result.Ok<TrashOperationSnapshot?>(null);
        }

        var change = TrashOperationSnapshot.FromDomain(domain);
        var accepted = await OperationWriter!.TryUpdateAsync(change, observed, cancellationToken);
        if (accepted.IsFailed)
        {
            return Result.Fail<TrashOperationSnapshot?>(accepted.Errors);
        }

        if (!accepted.Value)
        {
            return Result.Ok<TrashOperationSnapshot?>(null);
        }

        var saveResult = await UnitOfWork!.SaveChangesAsync(cancellationToken);
        return saveResult.IsFailed
            ? Result.Fail<TrashOperationSnapshot?>(saveResult.Errors)
            : Result.Ok<TrashOperationSnapshot?>(change);
    }

    /// <summary>
    /// 하위 항목을 batch마다 한 트랜잭션으로 처리한다. 저장 시 버전 충돌이면 같은 batch를 다시 읽고, lease를 잃으면
    /// 멈춘다. 하위 처리가 끝나면 루트를 마지막으로 바꾼다.
    /// </summary>
    private async Task<Result<ProcessTrashOperationResultDto>> ProcessTreeAsync(
        TrashOperationSnapshot claimed,
        TrashRootEntry root,
        long? originalTrashOperationId,
        CancellationToken cancellationToken)
    {
        var current = claimed;
        while (true)
        {
            var stepResult = await TransactionExecutor!.ExecuteAsync(
                ct => TransitionBatchAsync(current, originalTrashOperationId, ct),
                cancellationToken: cancellationToken);
            if (stepResult.IsFailed)
            {
                if (TrashUseCaseSupport.HasCode(stepResult.Errors, ErrorCodes.Common.PreconditionFailed))
                {
                    continue;
                }

                return await ResolveStopAsync(current, stepResult.Errors, cancellationToken);
            }

            if (stepResult.Value.Stop == BatchStop.Exhausted)
            {
                break;
            }

            current = stepResult.Value.Change!;
        }

        return await CompleteAsync(current, root, releasedBytes: null, cancellationToken);
    }

    private async Task<Result<BatchStep>> TransitionBatchAsync(
        TrashOperationSnapshot current,
        long? originalTrashOperationId,
        CancellationToken cancellationToken)
    {
        var readResult = await TreeReader!.ReadBatchAsync(current, originalTrashOperationId, cancellationToken);
        if (readResult.IsFailed)
        {
            return Result.Fail<BatchStep>(readResult.Errors);
        }

        var batch = readResult.Value;
        if (batch.Folders.Count == 0 && batch.Files.Count == 0)
        {
            return Result.Ok(new BatchStep(BatchStop.Exhausted, null));
        }

        var now = Clock!.UtcNow;
        var foldersResult = await StageTransitionsAsync(
            batch.Folders.Select(TrashRootEntry.FromFolder), current, originalTrashOperationId, now, cancellationToken);
        if (foldersResult.IsFailed)
        {
            return Result.Fail<BatchStep>(foldersResult.Errors);
        }

        var filesResult = await StageTransitionsAsync(
            batch.Files.Select(TrashRootEntry.FromFile), current, originalTrashOperationId, now, cancellationToken);
        if (filesResult.IsFailed)
        {
            return Result.Fail<BatchStep>(filesResult.Errors);
        }

        var advanceResult = await AdvanceAsync(
            current, batch.NextCursor, current.ProcessedCount + foldersResult.Value + filesResult.Value, now, cancellationToken);
        if (advanceResult.IsFailed)
        {
            return Result.Fail<BatchStep>(advanceResult.Errors);
        }

        var saveResult = await UnitOfWork!.SaveChangesAsync(cancellationToken);
        return saveResult.IsFailed
            ? Result.Fail<BatchStep>(saveResult.Errors)
            : Result.Ok(new BatchStep(BatchStop.Advanced, advanceResult.Value));
    }

    /// <summary>항목을 도메인 행위로 바꾸고 관찰한 버전으로 저장을 등록한다. 이미 목표 상태인 항목은 건너뛴다.</summary>
    private async Task<Result<long>> StageTransitionsAsync(
        IEnumerable<TrashRootEntry> entries,
        TrashOperationSnapshot current,
        long? originalTrashOperationId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        long processed = 0;
        foreach (var entry in entries)
        {
            var observedVersion = entry.Version;
            var transitionResult = TransitionInPlace(entry, current, originalTrashOperationId, now);
            if (transitionResult.IsFailed)
            {
                return Result.Fail<long>(transitionResult.Errors);
            }

            if (!transitionResult.Value)
            {
                continue;
            }

            var writeResult = await entry.WriteAsync(FolderWriter!, FileWriter!, observedVersion, cancellationToken);
            if (writeResult.IsFailed)
            {
                return Result.Fail<long>(writeResult.Errors);
            }

            processed++;
        }

        return Result.Ok(processed);
    }

    private static Result<bool> Changed(Result transition) =>
        transition.IsSuccess ? Result.Ok(true) : Result.Fail<bool>(transition.Errors);

    /// <summary>TRASH는 ACTIVE 항목을, RESTORE는 루트와 같은 TRASH 작업의 TRASHED 항목을 바꾼다. true면 바꿔 세었다.</summary>
    private static Result<bool> TransitionInPlace(
        TrashRootEntry entry,
        TrashOperationSnapshot current,
        long? originalTrashOperationId,
        DateTimeOffset now)
    {
        if (current.OperationType == TrashOperationType.Trash)
        {
            return entry.Status switch
            {
                ContentLifecycleStatus.Active => Changed(entry.BeginTrash(current.Id, now))
                    .Bind(_ => Changed(entry.MarkTrashed(now))),
                ContentLifecycleStatus.Trashed => Result.Ok(false),
                _ => Result.Fail<bool>(TrashUseCaseSupport.InvalidState()),
            };
        }

        if (entry.Status == ContentLifecycleStatus.Trashed)
        {
            return entry.TrashOperationId != originalTrashOperationId
                ? Result.Ok(false)
                : Changed(entry.RestoreInPlace(now));
        }

        return entry.Status is ContentLifecycleStatus.Active or ContentLifecycleStatus.Purging
            or ContentLifecycleStatus.Purged
            ? Result.Ok(false)
            : Result.Fail<bool>(TrashUseCaseSupport.InvalidState());
    }

    /// <summary>
    /// 영구 삭제는 TRASHED 하위를 PURGING으로 바꾸고 커밋한 뒤 저장소를 지운다. 지운 파일은 다음 트랜잭션에서
    /// PURGED로 확정하고 사용량을 줄인다. 파일 루트는 저장소 삭제와 확정을 완료 단계에서 루트에 적용한다.
    /// </summary>
    private async Task<Result<ProcessTrashOperationResultDto>> ProcessPurgeAsync(
        TrashOperationSnapshot claimed,
        TrashRootEntry root,
        CancellationToken cancellationToken)
    {
        var current = claimed;
        while (true)
        {
            var batchResult = await TransactionExecutor!.ExecuteAsync(
                ct => BeginPurgeBatchAsync(current, ct),
                cancellationToken: cancellationToken);
            if (batchResult.IsFailed)
            {
                if (TrashUseCaseSupport.HasCode(batchResult.Errors, ErrorCodes.Common.PreconditionFailed))
                {
                    continue;
                }

                return await ResolveStopAsync(current, batchResult.Errors, cancellationToken);
            }

            if (batchResult.Value is not { } batch)
            {
                break;
            }

            current = batch.Change;
            foreach (var file in batch.Files)
            {
                var deleteResult = await StorageDeleter!.DeleteAsync(file, cancellationToken);
                if (deleteResult.IsFailed)
                {
                    return await FailAsync(current, ErrorCodes.Trash.StorageDeleteFailed, cancellationToken);
                }
            }

            var finalizeResult = await TransactionExecutor.ExecuteAsync(
                ct => FinalizePurgedBatchAsync(current, batch.Files, ct),
                cancellationToken: cancellationToken);
            if (finalizeResult.IsFailed)
            {
                if (TrashUseCaseSupport.HasCode(finalizeResult.Errors, ErrorCodes.Common.PreconditionFailed))
                {
                    continue;
                }

                return await ResolveStopAsync(current, finalizeResult.Errors, cancellationToken);
            }

            current = finalizeResult.Value;
        }

        if (root.File is { } rootFile)
        {
            var deleteResult = await StorageDeleter.DeleteAsync(rootFile, cancellationToken);
            if (deleteResult.IsFailed)
            {
                return await FailAsync(current, ErrorCodes.Trash.StorageDeleteFailed, cancellationToken);
            }
        }

        return await CompleteAsync(current, root, root.File?.SizeBytes, cancellationToken);
    }

    /// <summary>
    /// TRASHED 하위를 PURGING으로 바꾸고, 저장소 삭제가 끝나지 않은 PURGING 파일과 하위 항목이 모두 정리된
    /// PURGING 폴더를 다음 단계 대상으로 돌려준다. 더 처리할 하위가 없으면 null이다.
    /// </summary>
    private async Task<Result<PurgeBatch?>> BeginPurgeBatchAsync(
        TrashOperationSnapshot current,
        CancellationToken cancellationToken)
    {
        var readResult = await TreeReader!.ReadBatchAsync(current, originalTrashOperationId: null, cancellationToken);
        if (readResult.IsFailed)
        {
            return Result.Fail<PurgeBatch?>(readResult.Errors);
        }

        var batch = readResult.Value;
        if (batch.Folders.Count == 0 && batch.Files.Count == 0)
        {
            return Result.Ok<PurgeBatch?>(null);
        }

        var now = Clock!.UtcNow;
        long processed = 0;
        var purgedFolders = new List<ShareLinkTarget>();
        foreach (var folder in batch.Folders)
        {
            var observedVersion = folder.Version;
            switch (folder.Status)
            {
                case ContentLifecycleStatus.Trashed:
                    var beginResult = folder.BeginPurge(current.Id, now);
                    if (beginResult.IsFailed)
                    {
                        return Result.Fail<PurgeBatch?>(beginResult.Errors);
                    }

                    break;
                case ContentLifecycleStatus.Purging:
                    var purgeResult = folder.MarkPurged(now);
                    if (purgeResult.IsFailed)
                    {
                        return Result.Fail<PurgeBatch?>(purgeResult.Errors);
                    }

                    purgedFolders.Add(ShareLinkTarget.Folder(folder.SpaceId, folder.MountId, folder.Id));
                    processed++;
                    break;
                case ContentLifecycleStatus.Purged:
                    continue;
                default:
                    return Result.Fail<PurgeBatch?>(TrashUseCaseSupport.InvalidState());
            }

            var writeResult = await FolderWriter!.UpdateAsync(folder, observedVersion, cancellationToken);
            if (writeResult.IsFailed)
            {
                return Result.Fail<PurgeBatch?>(writeResult.Errors);
            }
        }

        var files = new List<File>();
        foreach (var file in batch.Files)
        {
            switch (file.LifecycleStatus)
            {
                case ContentLifecycleStatus.Trashed:
                    var observedVersion = file.Version;
                    var beginResult = file.BeginPurge(current.Id, now);
                    if (beginResult.IsFailed)
                    {
                        return Result.Fail<PurgeBatch?>(beginResult.Errors);
                    }

                    var writeResult = await FileWriter!.UpdateAsync(file, observedVersion, cancellationToken);
                    if (writeResult.IsFailed)
                    {
                        return Result.Fail<PurgeBatch?>(writeResult.Errors);
                    }

                    files.Add(file);
                    break;
                case ContentLifecycleStatus.Purging:
                    files.Add(file);
                    break;
                case ContentLifecycleStatus.Purged:
                    break;
                default:
                    return Result.Fail<PurgeBatch?>(TrashUseCaseSupport.InvalidState());
            }
        }

        var revokeResult = await RevokeShareLinksAsync(purgedFolders, now, cancellationToken);
        if (revokeResult.IsFailed)
        {
            return Result.Fail<PurgeBatch?>(revokeResult.Errors);
        }

        var advanceResult = await AdvanceAsync(current, batch.NextCursor, current.ProcessedCount + processed, now, cancellationToken);
        if (advanceResult.IsFailed)
        {
            return Result.Fail<PurgeBatch?>(advanceResult.Errors);
        }

        var saveResult = await UnitOfWork!.SaveChangesAsync(cancellationToken);
        return saveResult.IsFailed
            ? Result.Fail<PurgeBatch?>(saveResult.Errors)
            : Result.Ok<PurgeBatch?>(new PurgeBatch(advanceResult.Value, files));
    }

    /// <summary>
    /// 저장소를 지운 파일을 PURGED로 확정하고, 그 파일을 대상으로 한 공유 링크를 폐기하며, 크기 합계만큼 Space 사용량을
    /// 줄인다. 확정은 이 트랜잭션의 저장으로 끝난다.
    /// </summary>
    private async Task<Result<TrashOperationSnapshot>> FinalizePurgedBatchAsync(
        TrashOperationSnapshot current,
        IReadOnlyList<File> files,
        CancellationToken cancellationToken)
    {
        var now = Clock!.UtcNow;
        long releasedBytes = 0;
        foreach (var file in files)
        {
            var observedVersion = file.Version;
            var markResult = file.MarkPurged(now);
            if (markResult.IsFailed)
            {
                return Result.Fail<TrashOperationSnapshot>(markResult.Errors);
            }

            var writeResult = await FileWriter!.UpdateAsync(file, observedVersion, cancellationToken);
            if (writeResult.IsFailed)
            {
                return Result.Fail<TrashOperationSnapshot>(writeResult.Errors);
            }

            releasedBytes += file.SizeBytes;
        }

        var revokeResult = await RevokeShareLinksAsync(
            files.Select(file => ShareLinkTarget.File(file.SpaceId, file.MountId, file.Id)).ToArray(), now, cancellationToken);
        if (revokeResult.IsFailed)
        {
            return Result.Fail<TrashOperationSnapshot>(revokeResult.Errors);
        }

        if (releasedBytes > 0)
        {
            var releaseResult = await ReleaseUsageAsync(current.SpaceId, releasedBytes, now, cancellationToken);
            if (releaseResult.IsFailed)
            {
                return Result.Fail<TrashOperationSnapshot>(releaseResult.Errors);
            }
        }

        var advanceResult = await AdvanceAsync(current, current.Cursor, current.ProcessedCount + files.Count, now, cancellationToken);
        if (advanceResult.IsFailed)
        {
            return advanceResult;
        }

        var saveResult = await UnitOfWork!.SaveChangesAsync(cancellationToken);
        return saveResult.IsFailed ? Result.Fail<TrashOperationSnapshot>(saveResult.Errors) : advanceResult;
    }

    /// <summary>루트를 최종 상태로 바꾸고 작업을 완료한다. 루트를 품고 기다리던 작업을 같은 트랜잭션에서 다시 전달한다.</summary>
    private async Task<Result<ProcessTrashOperationResultDto>> CompleteAsync(
        TrashOperationSnapshot current,
        TrashRootEntry root,
        long? releasedBytes,
        CancellationToken cancellationToken)
    {
        var result = await TransactionExecutor!.ExecuteAsync(
            ct => CompleteInTransactionAsync(current, root, releasedBytes, ct),
            cancellationToken: cancellationToken);
        return result.IsFailed ? await ResolveStopAsync(current, result.Errors, cancellationToken) : result;
    }

    private async Task<Result<ProcessTrashOperationResultDto>> CompleteInTransactionAsync(
        TrashOperationSnapshot current,
        TrashRootEntry root,
        long? releasedBytes,
        CancellationToken cancellationToken)
    {
        var now = Clock!.UtcNow;
        var domain = current.ToDomain();
        if (domain.Complete(current.WorkerId!, current.ProcessedCount + 1, now).IsFailed)
        {
            return Result.Fail<ProcessTrashOperationResultDto>(TrashUseCaseSupport.LeaseLost);
        }

        var change = TrashOperationSnapshot.FromDomain(domain);
        var guardedResult = await GuardedUpdateAsync(change, current, cancellationToken);
        if (guardedResult.IsFailed)
        {
            return Result.Fail<ProcessTrashOperationResultDto>(guardedResult.Errors);
        }

        var observedVersion = root.Version;
        var transitionResult = current.OperationType switch
        {
            TrashOperationType.Trash => root.MarkTrashed(now),
            TrashOperationType.Restore => root.MarkRestored(now),
            _ => root.MarkPurged(now),
        };
        if (transitionResult.IsFailed)
        {
            return Result.Fail<ProcessTrashOperationResultDto>(transitionResult.Errors);
        }

        var writeResult = await root.WriteAsync(FolderWriter!, FileWriter!, observedVersion, cancellationToken);
        if (writeResult.IsFailed)
        {
            return Result.Fail<ProcessTrashOperationResultDto>(writeResult.Errors);
        }

        if (current.OperationType == TrashOperationType.Purge)
        {
            var revokeResult = await RevokeShareLinksAsync([ShareLinkTargetOf(root)], now, cancellationToken);
            if (revokeResult.IsFailed)
            {
                return Result.Fail<ProcessTrashOperationResultDto>(revokeResult.Errors);
            }
        }

        if (releasedBytes is > 0)
        {
            var releaseResult = await ReleaseUsageAsync(current.SpaceId, releasedBytes.Value, now, cancellationToken);
            if (releaseResult.IsFailed)
            {
                return Result.Fail<ProcessTrashOperationResultDto>(releaseResult.Errors);
            }
        }

        var completion = current.OperationType switch
        {
            TrashOperationType.Trash => TrashOperationEventKind.TreeTrashed,
            TrashOperationType.Restore => TrashOperationEventKind.TreeRestored,
            _ => TrashOperationEventKind.TreePurged,
        };
        var eventResult = await EventWriter!.AddAsync(completion, change.PublicId, cancellationToken);
        if (eventResult.IsFailed)
        {
            return Result.Fail<ProcessTrashOperationResultDto>(eventResult.Errors);
        }

        var waitingResult = await OperationReader!.ReadWaitingOnAsync(change, cancellationToken);
        if (waitingResult.IsFailed)
        {
            return Result.Fail<ProcessTrashOperationResultDto>(waitingResult.Errors);
        }

        foreach (var waiting in waitingResult.Value)
        {
            var redeliveryResult = await EventWriter.AddAsync(
                TrashOperationEventKind.TrashOperationRequested, waiting.PublicId, cancellationToken);
            if (redeliveryResult.IsFailed)
            {
                return Result.Fail<ProcessTrashOperationResultDto>(redeliveryResult.Errors);
            }
        }

        var saveResult = await UnitOfWork!.SaveChangesAsync(cancellationToken);
        return saveResult.IsFailed
            ? Result.Fail<ProcessTrashOperationResultDto>(saveResult.Errors)
            : Result.Ok(new ProcessTrashOperationResultDto(TrashOperationStatus.Completed, null, null));
    }

    /// <summary>이번 시도의 실패를 별도 트랜잭션에 기록한다. 시도 수가 최대이면 RETRY_EXHAUSTED를 남기고 원래 원인은 결과에 담는다.</summary>
    private async Task<Result<ProcessTrashOperationResultDto>> FailAsync(
        TrashOperationSnapshot claimed,
        string failureCode,
        CancellationToken cancellationToken)
    {
        var recorded = claimed.Attempt >= MaxAttempts ? ErrorCodes.Trash.RetryExhausted : failureCode;
        var result = await TransactionExecutor!.ExecuteAsync(
            ct => FailInTransactionAsync(claimed, recorded, failureCode, ct),
            cancellationToken: cancellationToken);
        if (result.IsSuccess)
        {
            return result;
        }

        return TrashUseCaseSupport.IsLeaseLost(result.Errors)
            ? Result.Ok(Stopped(claimed))
            : Result.Fail<ProcessTrashOperationResultDto>(result.Errors);
    }

    private async Task<Result<ProcessTrashOperationResultDto>> FailInTransactionAsync(
        TrashOperationSnapshot claimed,
        string recorded,
        string failureCode,
        CancellationToken cancellationToken)
    {
        var domain = claimed.ToDomain();
        if (domain.Fail(claimed.WorkerId!, recorded, Clock!.UtcNow).IsFailed)
        {
            return Result.Fail<ProcessTrashOperationResultDto>(TrashUseCaseSupport.LeaseLost);
        }

        var change = TrashOperationSnapshot.FromDomain(domain);
        var guardedResult = await GuardedUpdateAsync(change, claimed, cancellationToken);
        if (guardedResult.IsFailed)
        {
            return Result.Fail<ProcessTrashOperationResultDto>(guardedResult.Errors);
        }

        var eventResult = await EventWriter!.AddAsync(
            TrashOperationEventKind.TrashOperationFailed, change.PublicId, cancellationToken);
        if (eventResult.IsFailed)
        {
            return Result.Fail<ProcessTrashOperationResultDto>(eventResult.Errors);
        }

        var saveResult = await UnitOfWork!.SaveChangesAsync(cancellationToken);
        return saveResult.IsFailed
            ? Result.Fail<ProcessTrashOperationResultDto>(saveResult.Errors)
            : Result.Ok(new ProcessTrashOperationResultDto(TrashOperationStatus.Failed, recorded, failureCode));
    }

    private Task<Result<ProcessTrashOperationResultDto>> ResolveStopAsync(
        TrashOperationSnapshot current,
        IEnumerable<IError> errors,
        CancellationToken cancellationToken) =>
        TrashUseCaseSupport.IsLeaseLost(errors)
            ? Task.FromResult(Result.Ok(Stopped(current)))
            : FailAsync(current, FailureCodeOf(errors), cancellationToken);

    /// <summary>
    /// PURGED로 확정한 항목을 대상으로 하는 공유 링크의 폐기를 같은 트랜잭션에 등록한다(SH-13). 확정한 항목이 없으면
    /// 부르지 않는다.
    /// </summary>
    private Task<Result> RevokeShareLinksAsync(
        IReadOnlyCollection<ShareLinkTarget> purgedTargets,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        purgedTargets.Count == 0
            ? Task.FromResult(Result.Ok())
            : ShareLinkRevoker!.RevokeForPurgedTargetsAsync(purgedTargets, now, cancellationToken);

    private static ShareLinkTarget ShareLinkTargetOf(TrashRootEntry root) =>
        root.Folder is { } folder
            ? ShareLinkTarget.Folder(folder.SpaceId, folder.MountId, folder.Id)
            : ShareLinkTarget.File(root.File!.SpaceId, root.File.MountId, root.File.Id);

    private async Task<Result<TrashOperationSnapshot>> AdvanceAsync(
        TrashOperationSnapshot current,
        string? cursor,
        long processedCount,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var domain = current.ToDomain();
        if (domain.Advance(current.WorkerId!, cursor, processedCount, now + LeaseDuration, now).IsFailed)
        {
            return Result.Fail<TrashOperationSnapshot>(TrashUseCaseSupport.LeaseLost);
        }

        return await GuardedUpdateAsync(TrashOperationSnapshot.FromDomain(domain), current, cancellationToken);
    }

    /// <summary>관찰한 lease 소유자와 상태가 여전히 일치할 때만 변경을 등록한다. 다른 처리자가 먼저 변경했으면 lease를 잃었다.</summary>
    private async Task<Result<TrashOperationSnapshot>> GuardedUpdateAsync(
        TrashOperationSnapshot change,
        TrashOperationSnapshot observed,
        CancellationToken cancellationToken)
    {
        var accepted = await OperationWriter!.TryUpdateAsync(change, observed, cancellationToken);
        if (accepted.IsFailed)
        {
            return Result.Fail<TrashOperationSnapshot>(accepted.Errors);
        }

        return accepted.Value
            ? Result.Ok(change)
            : Result.Fail<TrashOperationSnapshot>(TrashUseCaseSupport.LeaseLost);
    }

    private async Task<Result> ReleaseUsageAsync(
        long spaceId,
        long bytes,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var findResult = await SpaceRepository!.FindByIdAsync(spaceId, cancellationToken);
        if (findResult.IsFailed)
        {
            return Result.Fail(findResult.Errors);
        }

        if (findResult.Value is not { } space)
        {
            return Result.Fail(TrashUseCaseSupport.InvalidState());
        }

        var observedVersion = space.Version;
        var releaseResult = space.ReleaseUsedStorage(bytes, now);
        return releaseResult.IsFailed
            ? releaseResult
            : await SpaceRepository.UpdateAsync(space, observedVersion, cancellationToken);
    }
}
