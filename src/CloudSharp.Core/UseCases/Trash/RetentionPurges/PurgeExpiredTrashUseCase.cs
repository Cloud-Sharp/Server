using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Persistence.Spaces;
using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.UseCases.Trash.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Trash.RetentionPurges;

public sealed class PurgeExpiredTrashUseCase : IUseCase<PurgeExpiredTrashCommand, PurgeExpiredTrashResultDto>
{
    private ITrashRetentionReader RetentionReader { get; } = null!;
    private ISpaceRepository SpaceRepository { get; } = null!;
    private IContentTreeLock TreeLock { get; } = null!;
    private IFolderReader FolderReader { get; } = null!;
    private IFileReader FileReader { get; } = null!;
    private IFolderAncestryReader AncestryReader { get; } = null!;
    private ITrashOperationReader OperationReader { get; } = null!;
    private ITrashOperationWriter OperationWriter { get; } = null!;
    private IFolderWriter FolderWriter { get; } = null!;
    private IFileWriter FileWriter { get; } = null!;
    private ITrashOperationEventWriter EventWriter { get; } = null!;
    private ITrashOperationAuditWriter AuditWriter { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; } = null!;
    private TimeSpan RetentionPeriod { get; }

    public PurgeExpiredTrashUseCase() { }

    internal PurgeExpiredTrashUseCase(
        ITrashRetentionReader retentionReader,
        ISpaceRepository spaceRepository,
        IContentTreeLock treeLock,
        IFolderReader folderReader,
        IFileReader fileReader,
        IFolderAncestryReader ancestryReader,
        ITrashOperationReader operationReader,
        ITrashOperationWriter operationWriter,
        IFolderWriter folderWriter,
        IFileWriter fileWriter,
        ITrashOperationEventWriter eventWriter,
        ITrashOperationAuditWriter auditWriter,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock,
        TimeSpan retentionPeriod)
    {
        RetentionReader = retentionReader;
        SpaceRepository = spaceRepository;
        TreeLock = treeLock;
        FolderReader = folderReader;
        FileReader = fileReader;
        AncestryReader = ancestryReader;
        OperationReader = operationReader;
        OperationWriter = operationWriter;
        FolderWriter = folderWriter;
        FileWriter = fileWriter;
        EventWriter = eventWriter;
        AuditWriter = auditWriter;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
        RetentionPeriod = retentionPeriod;
    }

    public async Task<Result<PurgeExpiredTrashResultDto>> ExecuteAsync(
        PurgeExpiredTrashCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new PurgeExpiredTrashCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<PurgeExpiredTrashResultDto>();
        }

        if (RetentionReader is null || SpaceRepository is null || TreeLock is null || FolderReader is null
            || FileReader is null || AncestryReader is null || OperationReader is null || OperationWriter is null
            || FolderWriter is null || FileWriter is null || EventWriter is null || AuditWriter is null
            || UnitOfWork is null || TransactionExecutor is null || Clock is null)
        {
            return Result.Fail<PurgeExpiredTrashResultDto>(CommonError.DependencyUnavailable());
        }

        var now = Clock.UtcNow;
        var cutoff = now - RetentionPeriod;
        var expiredResult = await RetentionReader.ReadExpiredAsync(cutoff, cancellationToken);
        if (expiredResult.IsFailed)
        {
            return Result.Fail<PurgeExpiredTrashResultDto>(expiredResult.Errors);
        }

        foreach (var candidate in expiredResult.Value)
        {
            var purgeResult = await TransactionExecutor.ExecuteAsync(
                ct => PurgeRootAsync(candidate, cutoff, now, ct),
                cancellationToken: cancellationToken);
            if (purgeResult.IsFailed && !purgeResult.Errors.All(TrashUseCaseSupport.IsConcurrentChange))
            {
                return Result.Fail<PurgeExpiredTrashResultDto>(purgeResult.Errors);
            }
        }

        return Result.Ok(new PurgeExpiredTrashResultDto());
    }

    /// <summary>
    /// 잠금 아래에서 루트가 아직 만료된 휴지통 항목인지 다시 확인하고 TR-04와 같은 순서로 시스템 PURGE 작업을 만든다.
    /// 사용자 권한과 멱등 키가 없고 요청자가 없으며 보관된 Space·Mount에서도 만든다. 상태가 바뀌었거나 겹치면
    /// 다음 주기에 다시 보도록 건너뛴다.
    /// </summary>
    private async Task<Result> PurgeRootAsync(
        TrashRetentionCandidate candidate,
        DateTimeOffset cutoff,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var lockResult = await TreeLock!.AcquireAsync(candidate.MountId, ContentTreeLockMode.Exclusive, cancellationToken);
        if (lockResult.IsFailed)
        {
            return Result.Fail(lockResult.Errors);
        }

        if (lockResult.Value is not { } mount || mount.SpaceId != candidate.SpaceId)
        {
            return Result.Fail(CommonError.ResourceNotFound());
        }

        var spaceResult = await SpaceRepository!.FindByIdAsync(candidate.SpaceId, cancellationToken);
        if (spaceResult.IsFailed)
        {
            return Result.Fail(spaceResult.Errors);
        }

        if (spaceResult.Value is not { } space || space.Status is SpaceStatus.Deleting or SpaceStatus.Deleted)
        {
            return Result.Fail(CommonError.ResourceNotFound());
        }

        var rootResult = await TrashRequestSupport.ReadRootAsync(
            candidate.Target, candidate.MountId, FolderReader!, FileReader!, cancellationToken);
        if (rootResult.IsFailed)
        {
            return Result.Fail(rootResult.Errors);
        }

        if (rootResult.Value is not { } root || root.Status != ContentLifecycleStatus.Trashed
            || root.TrashedAt is null || root.TrashedAt > cutoff)
        {
            return Result.Fail(TrashUseCaseSupport.InvalidState());
        }

        var existingResult = await OperationReader!.FindUnfinishedAsync(
            candidate.MountId, root.EntryId, TrashOperationType.Purge, cancellationToken);
        if (existingResult.IsFailed)
        {
            return Result.Fail(existingResult.Errors);
        }

        if (existingResult.Value is not null)
        {
            return Result.Ok();
        }

        var ancestorsResult = await TrashRequestSupport.ReadAncestorsAsync(
            root, candidate.MountId, AncestryReader!, cancellationToken);
        if (ancestorsResult.IsFailed)
        {
            return Result.Fail(ancestorsResult.Errors);
        }

        var ancestorsCheck = TrashRequestSupport.ConfirmAncestors(ancestorsResult.Value, requireActive: false);
        if (ancestorsCheck.IsFailed)
        {
            return ancestorsCheck;
        }

        var operationResult = await TrashRequestSupport.AddOperationAsync(
            TrashOperationType.Purge,
            candidate.SpaceId,
            candidate.MountId,
            requestedByUserId: null,
            root,
            now,
            OperationWriter!,
            cancellationToken);
        if (operationResult.IsFailed)
        {
            return Result.Fail(operationResult.Errors);
        }

        var observedVersion = root.Version;
        var transitionResult = root.BeginPurge(operationResult.Value.Id, now);
        if (transitionResult.IsFailed)
        {
            return Result.Fail(transitionResult.Errors);
        }

        var writeResult = await root.WriteAsync(FolderWriter!, FileWriter!, observedVersion, cancellationToken);
        if (writeResult.IsFailed)
        {
            return TrashUseCaseSupport.TranslateRootWriteFailure(writeResult.Errors, isRestore: false);
        }

        return await TrashRequestSupport.CommitRequestAsync(
            operationResult.Value, EventWriter!, AuditWriter!, UnitOfWork!, isRestore: false, cancellationToken);
    }
}
