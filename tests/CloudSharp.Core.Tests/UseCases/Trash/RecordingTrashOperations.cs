using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.TestSupport.Fakes;
using FluentResults;

namespace CloudSharp.Core.Tests.UseCases.Trash;

internal sealed class RecordingTrashOperations(FakePersistenceSession? session = null, RecordingTrashEffects? effects = null)
    : ITrashOperationReader, ITrashOperationWriter
{
    private readonly Dictionary<Guid, TrashOperationSnapshot> _operations = [];

    public List<(long? SpaceId, Guid PublicId)> Reads { get; } = [];
    public List<(long MountId, long TargetEntryId, TrashOperationType Type)> UnfinishedReads { get; } = [];
    public List<TrashOperationSnapshot> EarlierChecks { get; } = [];
    public List<TrashOperationSnapshot> WaitingReads { get; } = [];
    public List<(string? Cursor, int Limit)> FailedPageReads { get; } = [];
    public List<TrashOperationSnapshot> Adds { get; } = [];
    public List<(TrashOperationSnapshot Change, TrashOperationSnapshot Observed)> Updates { get; } = [];
    public FailedTrashOperationReadPage FailedPage { get; set; } = new([], null);
    public bool HasEarlierUnfinishedDescendant { get; set; }
    public IReadOnlyList<TrashOperationSnapshot> Waiting { get; set; } = [];
    public IError? ReadFailure { get; set; }
    public Result<long> AddResult { get; set; } = Result.Ok(TrashTestData.NewOperationId);
    public Func<TrashOperationSnapshot, bool> AcceptUpdate { get; set; } = _ => true;

    public void Seed(TrashOperationSnapshot operation) => _operations.Add(operation.PublicId, operation);

    public Task<Result<TrashOperationSnapshot?>> ReadAsync(
        long spaceId, Guid operationPublicId, CancellationToken cancellationToken = default)
    {
        Reads.Add((spaceId, operationPublicId));
        var operation = _operations.GetValueOrDefault(operationPublicId);
        return Task.FromResult(ReadResult(operation?.SpaceId == spaceId ? operation : null));
    }

    public Task<Result<TrashOperationSnapshot?>> ReadAsync(
        Guid operationPublicId, CancellationToken cancellationToken = default)
    {
        Reads.Add((null, operationPublicId));
        return Task.FromResult(ReadResult(_operations.GetValueOrDefault(operationPublicId)));
    }

    public Task<Result<TrashOperationSnapshot?>> FindUnfinishedAsync(
        long mountId, long targetEntryId, TrashOperationType operationType, CancellationToken cancellationToken = default)
    {
        UnfinishedReads.Add((mountId, targetEntryId, operationType));
        var operation = _operations.Values.SingleOrDefault(candidate =>
            candidate.MountId == mountId && candidate.TargetEntryId == targetEntryId
            && candidate.OperationType == operationType && candidate.Status != TrashOperationStatus.Completed);
        return Task.FromResult(ReadResult(operation));
    }

    public Task<Result<bool>> HasEarlierUnfinishedDescendantAsync(
        TrashOperationSnapshot operation, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        EarlierChecks.Add(operation);
        return Task.FromResult(Result.Ok(HasEarlierUnfinishedDescendant));
    }

    public Task<Result<IReadOnlyList<TrashOperationSnapshot>>> ReadWaitingOnAsync(
        TrashOperationSnapshot operation, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        WaitingReads.Add(operation);
        return Task.FromResult(Result.Ok(Waiting));
    }

    public Task<Result<FailedTrashOperationReadPage>> ReadFailedPageAsync(
        string? cursor, int limit, CancellationToken cancellationToken = default)
    {
        FailedPageReads.Add((cursor, limit));
        return Task.FromResult(ReadFailure is { } failure
            ? Result.Fail<FailedTrashOperationReadPage>(failure)
            : Result.Ok(FailedPage));
    }

    public Task<Result<long>> AddAsync(
        TrashOperation operation, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        Adds.Add(TrashOperationSnapshot.FromDomain(operation));
        if (AddResult.IsSuccess) effects!.Capture(operation);
        return Task.FromResult(AddResult);
    }

    public Task<Result<bool>> TryUpdateAsync(
        TrashOperation operation, TrashOperationSnapshot observed, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        var change = TrashOperationSnapshot.FromDomain(operation);
        Updates.Add((change, observed));
        var accepted = AcceptUpdate(change);
        if (accepted) effects!.Capture(operation);
        return Task.FromResult(Result.Ok(accepted));
    }

    private Result<TrashOperationSnapshot?> ReadResult(TrashOperationSnapshot? operation) =>
        ReadFailure is { } failure ? Result.Fail<TrashOperationSnapshot?>(failure) : Result.Ok(operation);

    private void RequireTransaction()
    {
        if (session?.IsTransactionActive != true)
        {
            throw new InvalidOperationException("A trash operation write or dependency check requires a transaction.");
        }
    }
}
