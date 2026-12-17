using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.TrashOperations.Event;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using FluentResults;
using FluentValidation;

namespace CloudSharp.Core.Domain.TrashOperations;

/// <summary>
/// 휴지통 이동·복원·영구 삭제 작업의 실행 상태와 진행 위치를 관리한다.
/// 대상의 상태, 앞선 작업과의 관계, 영속 갱신 시점의 lease 일치는 유즈케이스와 저장 포트가 확인한다.
/// </summary>
public sealed class TrashOperation : AggregateRoot
{
    private static readonly CreationValidator CreateValidator = new();
    private static readonly WorkerIdValidator ClaimValidator = new();
    private static readonly FailureCodeValidator ErrorCodeValidator = new();

    public ContentLocation Location { get; private init; }
    public Guid? RequesterPublicId { get; private init; }
    public long Id { get; private set; }
    public Guid PublicId { get; private set; }
    public long SpaceId { get; private set; }
    public long MountId { get; private set; }
    public long? RequestedByUserId { get; private set; }
    public TrashOperationType OperationType { get; private set; }
    public TrashOperationTarget RootTarget { get; private set; }
    public TrashOperationStatus Status { get; private set; }
    public string? Cursor { get; private set; }
    public long ProcessedCount { get; private set; }
    public int Attempt { get; private set; }
    public string? WorkerId { get; private set; }
    public DateTimeOffset? LeaseExpiresAt { get; private set; }
    public string? LastErrorCode { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }

    private TrashOperation() { }

    public static Result<TrashOperation> Create(
        long spaceId,
        long mountId,
        long? requestedByUserId,
        TrashOperationType operationType,
        TrashOperationTarget rootTarget,
        DateTimeOffset now,
        ContentLocation location = default,
        Guid? requesterPublicId = null)
    {
        var operation = new TrashOperation
        {
            Location = location,
            RequesterPublicId = requesterPublicId,
            SpaceId = spaceId,
            MountId = mountId,
            RequestedByUserId = requestedByUserId,
            OperationType = operationType,
            RootTarget = rootTarget,
            Status = TrashOperationStatus.Pending,
            CreatedAt = now,
            UpdatedAt = now,
        };
        var validation = CreateValidator.Validate(operation);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<TrashOperation>();
        }

        operation.PublicId = Guid.CreateVersion7(now);
        operation.Raise(new TrashOperationRequested(operation.PublicId, now));
        return Result.Ok(operation);
    }

    /// <summary>영속 상태의 식별자, 진행 위치, 시도 수, lease와 시각을 보존해 복원한다.</summary>
    public static TrashOperation Reconstitute(
        long id,
        Guid publicId,
        long spaceId,
        long mountId,
        long? requestedByUserId,
        TrashOperationType operationType,
        TrashOperationTarget rootTarget,
        TrashOperationStatus status,
        string? cursor,
        long processedCount,
        int attempt,
        string? workerId,
        DateTimeOffset? leaseExpiresAt,
        string? lastErrorCode,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt,
        DateTimeOffset? startedAt,
        DateTimeOffset? completedAt,
        ContentLocation location = default,
        Guid? requesterPublicId = null)
    {
        if (id < 0 || !IsPublicId(publicId) || spaceId <= 0 || mountId <= 0 || requestedByUserId is <= 0
            || rootTarget.EntryId <= 0 || !IsPublicId(rootTarget.PublicId))
        {
            throw new ArgumentException("Invalid trash operation identity or reference.");
        }

        if (!Enum.IsDefined(operationType) || !Enum.IsDefined(rootTarget.Type) || !Enum.IsDefined(status)
            || processedCount < 0 || attempt < 0)
        {
            throw new ArgumentException("Invalid trash operation type, status or progress.");
        }

        if (createdAt.Offset != TimeSpan.Zero || updatedAt.Offset != TimeSpan.Zero || updatedAt < createdAt
            || !IsValidTimestamp(startedAt, createdAt, updatedAt)
            || !IsValidTimestamp(completedAt, startedAt ?? createdAt, updatedAt)
            || (leaseExpiresAt is { } lease && lease.Offset != TimeSpan.Zero))
        {
            throw new ArgumentException("Invalid trash operation timestamps.");
        }

        if (status == TrashOperationStatus.Processing
            && (!IsValidWorkerId(workerId) || startedAt is null || leaseExpiresAt is null || leaseExpiresAt <= startedAt))
        {
            throw new ArgumentException("A processing operation requires a worker, start time and lease.");
        }

        if (status is (TrashOperationStatus.Completed or TrashOperationStatus.Failed) && completedAt is null)
        {
            throw new ArgumentException("A finished attempt requires a completion time.", nameof(completedAt));
        }

        return new TrashOperation
        {
            Id = id,
            PublicId = publicId,
            Location = location,
            RequesterPublicId = requesterPublicId,
            SpaceId = spaceId,
            MountId = mountId,
            RequestedByUserId = requestedByUserId,
            OperationType = operationType,
            RootTarget = rootTarget,
            Status = status,
            Cursor = cursor,
            ProcessedCount = processedCount,
            Attempt = attempt,
            WorkerId = workerId,
            LeaseExpiresAt = leaseExpiresAt,
            LastErrorCode = lastErrorCode,
            CreatedAt = createdAt,
            UpdatedAt = updatedAt,
            StartedAt = startedAt,
            CompletedAt = completedAt,
        };
    }

    /// <summary>대기 중이거나 lease가 만료된 작업을 가져오고 시도 횟수를 올린다.</summary>
    public Result Start(string? workerId, DateTimeOffset leaseExpiresAt, DateTimeOffset now)
    {
        var expiredLease = Status == TrashOperationStatus.Processing && LeaseExpiresAt <= now;
        if (Status != TrashOperationStatus.Pending && !expiredLease)
        {
            return InvalidState("Only a pending operation or an operation with an expired lease can be started.");
        }

        if (!IsValidNow(now) || !IsFutureLease(leaseExpiresAt, now) || Attempt == int.MaxValue)
        {
            return InvalidState("Starting an operation requires valid claim timestamps and an available attempt number.");
        }

        var validation = ClaimValidator.Validate(workerId ?? string.Empty);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult();
        }

        Status = TrashOperationStatus.Processing;
        Attempt++;
        WorkerId = workerId;
        LeaseExpiresAt = leaseExpiresAt;
        StartedAt = now;
        CompletedAt = null;
        UpdatedAt = now;
        return Result.Ok();
    }

    /// <summary>현재 lease로 확정한 누적 처리 수와 다음 batch 위치를 기록한다.</summary>
    public Result Advance(
        string workerId,
        string? cursor,
        long processedCount,
        DateTimeOffset leaseExpiresAt,
        DateTimeOffset now)
    {
        if (!CanUpdateProcessing(workerId, now))
        {
            return InvalidState("Advancing an operation requires an active lease owned by the worker.");
        }

        if (processedCount < ProcessedCount || !IsFutureLease(leaseExpiresAt, now))
        {
            return InvalidState("Progress cannot decrease and the renewed lease must be in the future.");
        }

        Cursor = cursor;
        ProcessedCount = processedCount;
        LeaseExpiresAt = leaseExpiresAt;
        UpdatedAt = now;
        return Result.Ok();
    }

    /// <summary>루트까지 포함한 최종 처리 수를 기록하고 작업을 완료한다.</summary>
    public Result Complete(string workerId, long processedCount, DateTimeOffset now)
    {
        if (!CanUpdateProcessing(workerId, now))
        {
            return InvalidState("Completing an operation requires an active lease owned by the worker.");
        }

        if (processedCount < ProcessedCount)
        {
            return InvalidState("The final processed count cannot decrease.");
        }

        ProcessedCount = processedCount;
        EndAttempt(TrashOperationStatus.Completed, null, now);
        Raise(OperationType switch
        {
            TrashOperationType.Trash => new TreeTrashed(PublicId, Location.SpacePublicId, Location.MountPublicId, now),
            TrashOperationType.Restore => new TreeRestored(PublicId, Location.SpacePublicId, Location.MountPublicId, now),
            TrashOperationType.Purge => new TreePurged(PublicId, Location.SpacePublicId, Location.MountPublicId, RequesterPublicId, now),
            _ => throw new InvalidOperationException()
        });
        return Result.Ok();
    }

    /// <summary>이번 시도의 실패를 기록하고 다음 처리에 사용할 진행 위치를 보존한다.</summary>
    public Result Fail(string workerId, string? errorCode, DateTimeOffset now)
    {
        if (!CanUpdateProcessing(workerId, now))
        {
            return InvalidState("Failing an operation requires an active lease owned by the worker.");
        }

        var validation = ErrorCodeValidator.Validate(errorCode ?? string.Empty);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult();
        }

        EndAttempt(TrashOperationStatus.Failed, errorCode, now);
        Raise(new TrashOperationFailed(PublicId, Location.SpacePublicId, Location.MountPublicId, RequesterPublicId, errorCode!, now));
        return Result.Ok();
    }

    /// <summary>시도 수와 진행을 보존한 채 재시도 대기 상태로 돌린다.</summary>
    public Result Retry(DateTimeOffset now) => RequeueFailed(now, resetAttempt: false);

    /// <summary>관리자가 실패한 작업의 시도 수를 초기화하고 저장된 진행 위치부터 이어가게 한다.</summary>
    public Result Restart(DateTimeOffset now) => RequeueFailed(now, resetAttempt: true);

    private Result RequeueFailed(DateTimeOffset now, bool resetAttempt)
    {
        if (Status != TrashOperationStatus.Failed || !IsValidNow(now))
        {
            return InvalidState("Only a failed operation can be requeued with a valid timestamp.");
        }

        if (!resetAttempt && LastErrorCode == ErrorCodes.Trash.RetryExhausted)
        {
            return InvalidState("An exhausted operation requires an administrator restart.");
        }

        if (resetAttempt)
        {
            Attempt = 0;
        }

        Status = TrashOperationStatus.Pending;
        WorkerId = null;
        LeaseExpiresAt = null;
        StartedAt = null;
        CompletedAt = null;
        UpdatedAt = now;
        Raise(new TrashOperationRequested(PublicId, now));
        return Result.Ok();
    }

    private void EndAttempt(TrashOperationStatus status, string? errorCode, DateTimeOffset now)
    {
        Status = status;
        LastErrorCode = errorCode;
        WorkerId = null;
        LeaseExpiresAt = null;
        CompletedAt = now;
        UpdatedAt = now;
    }

    private bool CanUpdateProcessing(string workerId, DateTimeOffset now) =>
        Status == TrashOperationStatus.Processing && WorkerId == workerId && LeaseExpiresAt > now && IsValidNow(now);

    private bool IsValidNow(DateTimeOffset now) => now.Offset == TimeSpan.Zero && now >= UpdatedAt;

    private static bool IsFutureLease(DateTimeOffset leaseExpiresAt, DateTimeOffset now) =>
        leaseExpiresAt.Offset == TimeSpan.Zero && leaseExpiresAt > now;

    private static bool IsPublicId(Guid id) => id.Version == 7 && id.Variant is >= 8 and <= 11;

    private static bool IsValidWorkerId(string? workerId) =>
        !string.IsNullOrWhiteSpace(workerId) && workerId.Length <= 100;

    private static bool IsValidTimestamp(DateTimeOffset? value, DateTimeOffset earliest, DateTimeOffset latest) =>
        value is not { } timestamp || (timestamp.Offset == TimeSpan.Zero && timestamp >= earliest && timestamp <= latest);

    private static Result InvalidState(string message) => Result.Fail(new ContentError(ErrorCodes.Trash.InvalidState, message));

    private sealed class CreationValidator : AbstractValidator<TrashOperation>
    {
        public CreationValidator()
        {
            RuleFor(operation => operation.SpaceId).GreaterThan(0).WithErrorCode(ErrorCodes.Content.InvalidReference);
            RuleFor(operation => operation.MountId).GreaterThan(0).WithErrorCode(ErrorCodes.Content.InvalidReference);
            RuleFor(operation => operation.RequestedByUserId).GreaterThan(0).WithErrorCode(ErrorCodes.Content.InvalidReference);
            RuleFor(operation => operation.RootTarget.EntryId).GreaterThan(0).WithErrorCode(ErrorCodes.Content.InvalidReference);
            RuleFor(operation => operation.RootTarget.Type).IsInEnum().WithErrorCode(ErrorCodes.Trash.TargetTypeInvalid);

            RuleFor(operation => operation.RootTarget.PublicId).Must(IsPublicId)
                .WithErrorCode(ErrorCodes.Content.InvalidReference)
                .WithMessage("Target public ID must be an RFC-variant UUIDv7.");
            RuleFor(operation => operation.OperationType).IsInEnum().WithErrorCode(ErrorCodes.Trash.InvalidState);
            RuleFor(operation => operation.CreatedAt).Must(now => now.Offset == TimeSpan.Zero && now >= DateTimeOffset.UnixEpoch)
                .WithErrorCode(ErrorCodes.Trash.InvalidState)
                .WithMessage("Creation time must be UTC and at or after the Unix epoch.");
        }
    }

    private sealed class WorkerIdValidator : AbstractValidator<string>
    {
        public WorkerIdValidator()
        {
            RuleFor(workerId => workerId).Must(IsValidWorkerId)
                .WithErrorCode(ErrorCodes.Trash.WorkerIdInvalid)
                .WithMessage("Worker ID must be non-blank and at most 100 characters.");
        }
    }

    private sealed class FailureCodeValidator : AbstractValidator<string>
    {
        public FailureCodeValidator()
        {
            RuleFor(code => code).Must(code => !string.IsNullOrWhiteSpace(code) && code.Length <= 100)
                .WithErrorCode(ErrorCodes.Trash.InvalidState)
                .WithMessage("Failure code must be non-blank and at most 100 characters.");
        }
    }
}
