using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Workers;

/// <summary>
/// RP-58~63 IJobExecutionRepository의 PostgreSQL 계약이다. 케이스는
/// docs/tests/infrastructure/worker-job-repository-integration-test-cases.yaml을 따르고 포트 메서드별 partial 파일로 나눈다.
/// JobExecutionRepository가 구현되기 전까지 Explicit로 두어 필터 없는 전체 실행에서 제외한다.
/// </summary>
[TestFixture]
[Category("Integration")]
[Category("JobExecutionRepositoryContract")]
[NonParallelizable]
[Explicit("JobExecutionRepository RP-58~63 구현 전까지 명시 실행에서만 검증한다")]
public sealed partial class JobExecutionRepositoryIntegrationTests
{
    private JobExecutionTestDatabase? database;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        database = new JobExecutionTestDatabase("cloudsharp_job_execution_tests");
        await database.StartAsync();
    }

    [SetUp]
    public async Task SetUp() => await database!.ResetAsync();

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        if (database is not null)
        {
            await database.DisposeAsync();
        }
    }

    /// <summary>잠금을 기다리는 호출을 끝내는 방법이다.</summary>
    public enum CallInterruption
    {
        Cancel,
        TerminateSession,
    }

    /// <summary>먼저 쓴 트랜잭션을 끝내는 방법이다.</summary>
    public enum TransactionEnding
    {
        Commit,
        Rollback,
    }

    /// <summary>RP-60의 두 점유 경로다.</summary>
    public enum ClaimKind
    {
        Start,
        TakeOver,
    }

    /// <summary>RP-62의 두 확정 결과다.</summary>
    public enum CompletionKind
    {
        Succeeded,
        Failed,
    }

    /// <summary>RP-61·62가 넘긴 회차의 점유를 이미 잃은 행이다.</summary>
    public enum LostLease
    {
        ExpiredByMillisecond,
        TakenOver,
        Succeeded,
        Failed,
        Dead,
        UnknownJobId,
    }
}
