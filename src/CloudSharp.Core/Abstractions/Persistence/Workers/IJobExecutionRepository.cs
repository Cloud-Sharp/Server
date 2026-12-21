using CloudSharp.Core.Domain.Workers;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.Workers;

public sealed record JobExecutionRead(WorkerJobExecution? Execution, DateTimeOffset ObservedAt);

/// <summary>신규 등록과 인계의 조건을 구분한다. 인계에는 변경 전의 회차와 만료 시각을 넘긴다.</summary>
public abstract record JobClaim(JobDelivery Delivery)
{
    public sealed record Start(JobDelivery Delivery, Guid JobId, TimeSpan Duration) : JobClaim(Delivery);

    public sealed record TakeOver(JobDelivery Delivery, Guid JobId, int ExpectedAttempt,
        DateTimeOffset ExpectedLeaseExpiresAt, TimeSpan Duration) : JobClaim(Delivery);
}

public abstract record JobCompletion(JobLease Lease)
{
    public sealed record Succeeded(JobLease Lease, string? ResultJson) : JobCompletion(Lease);
    public sealed record Failed(JobLease Lease, Guid FailureId, string ErrorCode) : JobCompletion(Lease);
}

public sealed record JobDeadConfirmation(Guid JobId, int Attempt, Guid FailureId, string DlqMessageId);

/// <summary>실행 이력의 조회와 조건부 쓰기. 트랜잭션 경계는 호출자가 정한다.</summary>
public interface IJobExecutionRepository
{
    Task<Result<JobExecutionRead>> ReadAsync(JobExecutionKey key, CancellationToken cancellationToken = default);

    /// <summary>이력이 없는 키도 직렬화한다. 호출자의 트랜잭션에서 실행한다.</summary>
    Task<Result<JobExecutionRead>> LockAndReadAsync(JobExecutionKey key, CancellationToken cancellationToken = default);

    /// <summary>알림과 함께 저장할 새 성공·실패 이력만 등록한다.</summary>
    Task<Result> StageOutcomeAsync(WorkerJobExecution execution, CancellationToken cancellationToken = default);

    /// <summary>신규 등록 또는 만료 인계에 성공한 이력을 반환한다. 경합은 성공 값 null이다.</summary>
    Task<Result<WorkerJobExecution?>> TryAcquireAsync(JobClaim claim, CancellationToken cancellationToken = default);

    /// <summary>DB 시각에서 유효한 회차만 갱신한다. 점유를 잃었으면 false다.</summary>
    Task<Result<bool>> TryRenewAsync(JobLease lease, CancellationToken cancellationToken = default);

    /// <summary>점유 만료 전 같은 회차의 결과만 확정한다. 점유를 잃었으면 null이다.</summary>
    Task<Result<WorkerJobExecution?>> TryFinishAsync(JobCompletion completion, CancellationToken cancellationToken = default);

    /// <summary>같은 회차와 FailureId의 FAILED만 DEAD로 바꾼다. 0행이면 false다.</summary>
    Task<Result<bool>> TryConfirmDeadAsync(JobDeadConfirmation confirmation, CancellationToken cancellationToken = default);
}
