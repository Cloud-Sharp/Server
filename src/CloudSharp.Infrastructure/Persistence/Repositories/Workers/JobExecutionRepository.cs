using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Domain.Workers;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Workers;

/// <summary>
/// RP-58~63 실행 이력 저장소의 골격이다. 구현하기 전까지 DI에 등록하지 않는다.
/// 계약은 docs/repositories/worker-job-repositories.md, PostgreSQL 검증 케이스는
/// docs/tests/infrastructure/worker-job-repository-integration-test-cases.yaml에 있다.
/// </summary>
internal sealed class JobExecutionRepository : IJobExecutionRepository
{
    public Task<Result<JobExecutionRead>> ReadAsync(
        JobExecutionKey key, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result<JobExecutionRead>> LockAndReadAsync(
        JobExecutionKey key, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result> StageOutcomeAsync(
        WorkerJobExecution execution, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result<WorkerJobExecution?>> TryAcquireAsync(
        JobClaim claim, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result<bool>> TryRenewAsync(
        JobLease lease, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result<WorkerJobExecution?>> TryFinishAsync(
        JobCompletion completion, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result<bool>> TryConfirmDeadAsync(
        JobDeadConfirmation confirmation, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
