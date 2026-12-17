using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Folders;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.UseCases.Contents.Dtos;
using FluentResults;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.UseCases.Trash;

/// <summary>Mount 안에서 해석한 작업 루트다. 폴더나 파일 하나를 감싸 유형에 따른 분기를 한 곳에 둔다.</summary>
internal sealed class TrashRootEntry
{
    private TrashRootEntry(Folder? folder, File? file)
    {
        Folder = folder;
        File = file;
    }

    public Folder? Folder { get; }
    public File? File { get; }

    public ContentEntryType Type => Folder is not null ? ContentEntryType.Folder : ContentEntryType.File;
    public long EntryId => Folder?.Id ?? File!.Id;
    public Guid PublicId => Folder?.PublicId ?? File!.PublicId;
    public long? ParentFolderId => Folder is not null ? Folder.ParentFolderId : File!.ParentFolderId;
    public string Name => Folder?.Name ?? File!.Name;
    public string NormalizedName => Folder?.NormalizedName ?? File!.NormalizedName;
    public ContentLifecycleStatus Status => Folder?.Status ?? File!.LifecycleStatus;
    public long Version => Folder?.Version ?? File!.Version;
    public long? TrashOperationId => Folder is not null ? Folder.TrashOperationId : File!.TrashOperationId;
    public DateTimeOffset? TrashedAt => Folder is not null ? Folder.TrashedAt : File!.TrashedAt;

    public static TrashRootEntry FromFolder(Folder folder) => new(folder, null);

    public static TrashRootEntry FromFile(File file) => new(null, file);

    public Result BeginTrash(long operationId, DateTimeOffset now) =>
        Folder?.BeginTrash(operationId, now) ?? File!.BeginTrash(operationId, now);

    public Result MarkTrashed(DateTimeOffset now) => Folder?.MarkTrashed(now) ?? File!.MarkTrashed(now);

    public Result BeginRestore(long? parentFolderId, string? name, DateTimeOffset now) =>
        Folder?.BeginRestore(parentFolderId, name, now) ?? File!.BeginRestore(parentFolderId, name, now);

    public Result MarkRestored(DateTimeOffset now) => Folder?.MarkRestored(now) ?? File!.MarkRestored(now);

    /// <summary>하위 항목을 현재 위치와 이름 그대로 복원한다. 루트의 사전 전이에는 <see cref="BeginRestore"/>를 쓴다.</summary>
    public Result RestoreInPlace(DateTimeOffset now) => Restore(ParentFolderId, Name, now);

    private Result Restore(long? parentFolderId, string name, DateTimeOffset now) =>
        Folder?.Restore(parentFolderId, name, now) ?? File!.Restore(parentFolderId, name, now);

    public Result BeginPurge(long operationId, DateTimeOffset now) =>
        Folder?.BeginPurge(operationId, now) ?? File!.BeginPurge(operationId, now);

    public Result MarkPurged(DateTimeOffset now) => Folder?.MarkPurged(now) ?? File!.MarkPurged(now);

    public long SizeBytes => File?.SizeBytes ?? 0;

    /// <summary>조회 시 관찰한 버전을 낙관적 동시성 원본 값으로 삼아 현재 트랜잭션에 변경을 등록한다.</summary>
    public async Task<Result> WriteAsync(
        IFolderWriter folderWriter,
        IFileWriter fileWriter,
        long expectedVersion,
        CancellationToken cancellationToken)
    {
        if (Folder is { } folder)
        {
            return await folderWriter.UpdateAsync(folder, expectedVersion, cancellationToken);
        }

        return await fileWriter.UpdateAsync(File!, expectedVersion, cancellationToken);
    }
}

/// <summary>TR-02~04와 TR-07이 공유하는 루트 해석·조상 확인·작업 등록 절차다. 호출자는 활성 트랜잭션 안에서 부른다.</summary>
internal static class TrashRequestSupport
{
    internal static ContentTreeLockMode LockMode(ContentEntryType type) =>
        type == ContentEntryType.Folder ? ContentTreeLockMode.Exclusive : ContentTreeLockMode.Shared;

    /// <summary>대상 유형에 맞는 reader로 Mount 안의 루트를 읽는다. 없으면 성공한 null이다.</summary>
    internal static async Task<Result<TrashRootEntry?>> ReadRootAsync(
        TrashTarget target,
        long mountId,
        IFolderReader folderReader,
        IFileReader fileReader,
        CancellationToken cancellationToken)
    {
        if (target.Type == ContentEntryType.Folder)
        {
            var folderResult = await folderReader.ReadAsync(mountId, target.PublicId, cancellationToken);
            if (folderResult.IsFailed)
            {
                return Result.Fail<TrashRootEntry?>(folderResult.Errors);
            }

            var snapshot = folderResult.Value;
            return Result.Ok(snapshot is null || snapshot.Folder.PublicId != target.PublicId
                ? null
                : TrashRootEntry.FromFolder(snapshot.Folder));
        }

        var fileResult = await fileReader.ReadAsync(mountId, target.PublicId, cancellationToken);
        if (fileResult.IsFailed)
        {
            return Result.Fail<TrashRootEntry?>(fileResult.Errors);
        }

        var fileSnapshot = fileResult.Value;
        return Result.Ok(fileSnapshot is null || fileSnapshot.File.PublicId != target.PublicId
            ? null
            : TrashRootEntry.FromFile(fileSnapshot.File));
    }

    /// <summary>
    /// 루트의 조상 사슬을 가까운 것부터 읽는다. 폴더 루트는 자신이 포함된 사슬에서 자신을 빼고, 파일 루트는 부모 폴더의
    /// 사슬이며 Mount 최상위 항목은 빈 목록이다.
    /// </summary>
    internal static async Task<Result<IReadOnlyList<FolderAncestor>>> ReadAncestorsAsync(
        TrashRootEntry root,
        long mountId,
        IFolderAncestryReader ancestryReader,
        CancellationToken cancellationToken)
    {
        var folderId = root.Type == ContentEntryType.Folder ? root.EntryId : root.ParentFolderId;
        if (folderId is null)
        {
            return Result.Ok<IReadOnlyList<FolderAncestor>>([]);
        }

        var readResult = await ancestryReader.ReadAsync(mountId, folderId.Value, cancellationToken);
        if (readResult.IsFailed)
        {
            return Result.Fail<IReadOnlyList<FolderAncestor>>(readResult.Errors);
        }

        var chain = readResult.Value;
        if (chain.Count == 0 || chain[0].Id != folderId)
        {
            return Result.Fail<IReadOnlyList<FolderAncestor>>(CommonError.ResourceNotFound());
        }

        IReadOnlyList<FolderAncestor> ancestors = root.Type == ContentEntryType.Folder
            ? chain.Skip(1).ToArray()
            : chain;
        return Result.Ok(ancestors);
    }

    /// <summary>조상 중 다른 작업의 중간 상태가 있으면 겹침이다. TRASH는 조상이 모두 ACTIVE여야 한다.</summary>
    internal static Result ConfirmAncestors(IReadOnlyList<FolderAncestor> ancestors, bool requireActive)
    {
        if (ancestors.Any(ancestor => TrashUseCaseSupport.IsIntermediate(ancestor.Status)))
        {
            return Result.Fail(TrashUseCaseSupport.OperationConflict());
        }

        if (requireActive && ancestors.Any(ancestor => ancestor.Status != ContentLifecycleStatus.Active))
        {
            return Result.Fail(TrashUseCaseSupport.InvalidState());
        }

        return Result.Ok();
    }

    /// <summary>PENDING 작업을 만들어 등록하고 할당된 내부 ID를 반영한 snapshot을 돌려준다.</summary>
    internal static async Task<Result<TrashOperationSnapshot>> AddOperationAsync(
        TrashOperationType operationType,
        long spaceId,
        long mountId,
        long? requestedByUserId,
        TrashRootEntry root,
        DateTimeOffset now,
        ITrashOperationWriter operationWriter,
        CancellationToken cancellationToken,
        ContentLocation location = default)
    {
        var targetType = root.Type == ContentEntryType.Folder
            ? TrashOperationTargetType.Folder
            : TrashOperationTargetType.File;
        var createResult = TrashOperation.Create(
            spaceId,
            mountId,
            requestedByUserId,
            operationType,
            new TrashOperationTarget(root.EntryId, targetType, root.PublicId),
            now, location);
        if (createResult.IsFailed)
        {
            return Result.Fail<TrashOperationSnapshot>(createResult.Errors);
        }

        var snapshot = TrashOperationSnapshot.FromDomain(createResult.Value);
        var addResult = await operationWriter.AddAsync(snapshot, cancellationToken);
        if (addResult.IsFailed)
        {
            return Result.Fail<TrashOperationSnapshot>(addResult.Errors);
        }

        return Result.Ok(snapshot with { Id = addResult.Value });
    }

    /// <summary>
    /// 작업 전달 Outbox 이벤트와, 요청 유형이 감사를 남기는 경우 요청 감사를 등록한 뒤 저장한다.
    /// 저장 실패는 요청 오류로 바꾼다.
    /// </summary>
    internal static async Task<Result> CommitRequestAsync(
        TrashOperationSnapshot operation,
        ITrashOperationEventWriter eventWriter,
        ITrashOperationAuditWriter? auditWriter,
        IUnitOfWork unitOfWork,
        bool isRestore,
        CancellationToken cancellationToken)
    {
        var eventResult = await eventWriter.AddAsync(
            TrashOperationEventKind.TrashOperationRequested, operation.PublicId, cancellationToken);
        if (eventResult.IsFailed)
        {
            return eventResult;
        }

        if (auditWriter is not null)
        {
            var auditResult = await auditWriter.RecordRequestAsync(operation, cancellationToken);
            if (auditResult.IsFailed)
            {
                return auditResult;
            }
        }

        var saveResult = await unitOfWork.SaveChangesAsync(cancellationToken);
        return saveResult.IsSuccess
            ? Result.Ok()
            : TrashUseCaseSupport.TranslateRootWriteFailure(saveResult.Errors, isRestore);
    }
}
