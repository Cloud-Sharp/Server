# Persistence Transactions

Core의 transaction 포트를 EF Core로 구현하고 Dapper 명령을 같은 PostgreSQL
transaction에 참여시키는 규칙을 정의한다.

## 도메인 이벤트 적재

[DomainEventCollector](DomainEventCollector.cs)는 같은 DbContext의 Writer, UnitOfWork와 실행기가 공유한다. EF Writer는 변경을 등록한 직후 `dbContext.Events.Capture(aggregate)`를 호출한다. Dapper로 단일 Aggregate를 조건부 변경할 때는 `ExecuteMutationAsync`를 사용한다. 영향받은 행이 없으면 수집하지 않는다.

실행 전략이 재시도할 수 있는 작업은 콜백 안에서 다시 조회하고 변경을 등록한다. 중간 저장 후에도 커밋 전까지 Aggregate의 이벤트를 보존한다. 한 번 저장한 EventId는 다음 저장에서 건너뛴다. 유효하지 않은 공개 계약, 미등록 타입, 미저장 이벤트, 무시된 저장 실패는 커밋을 막는다. [트랜잭션 수명과 재전달](../../../../docs/adr/outbox-worker.md#저장과-트랜잭션-수명)을 참고한다.

## 구성 요소

| 구현 | 수명 | 역할 |
|---|---|---|
| `EfCoreTransactionExecutor` | Scoped | execution strategy 안에서 transaction을 시작하고 결과에 따라 commit/rollback한다. |
| `EfCoreUnitOfWork` | Scoped | UseCase가 요청한 저장을 수행하고 알려진 저장 실패를 Core 오류로 변환한다. |
| `DapperDbSession` | Scoped | `AppDbContext`의 connection과 현재 transaction으로 `CommandDefinition`을 만든다. |

세 구성 요소와 모든 EF Core 리포지토리는 동일한 요청 scope의 `AppDbContext`를
공유해야 한다. `AddPostgreSqlPersistence`가 필요한 scoped 등록을 수행한다.

## Dapper 리포지토리 구현

Dapper 리포지토리는 별도의 `NpgsqlConnection`을 생성하지 않는다. `DapperDbSession`이
제공하는 connection과 `CreateCommand`를 함께 사용해야 현재 EF Core transaction에
자동으로 참여한다.

```csharp
internal sealed class SpaceQuotaRepository(DapperDbSession dbSession)
{
    public async Task<bool> TryReserveAsync(
        long spaceId,
        long requestedBytes,
        CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE spaces
            SET storage_reserved_bytes = storage_reserved_bytes + @RequestedBytes
            WHERE id = @SpaceId
              AND storage_used_bytes + storage_reserved_bytes + @RequestedBytes
                  <= storage_quota_bytes
            """;

        var command = dbSession.CreateCommand(
            sql,
            new { SpaceId = spaceId, RequestedBytes = requestedBytes },
            cancellationToken: cancellationToken);

        var affectedRows = await dbSession.Connection.ExecuteAsync(command);
        return affectedRows == 1;
    }
}
```

`DapperDbSession.Connection`은 `AppDbContext`가 소유한다. 리포지토리는 connection을
직접 dispose하거나 닫지 않는다. `CreateCommand`를 사용하지 않고 SQL 문자열만 Dapper에
넘기면 현재 transaction이 빠질 수 있으므로 금지한다.

## 혼합 트랜잭션 실행 순서

```csharp
return await transactionExecutor.ExecuteAsync(
    async transactionCancellationToken =>
    {
        // Dapper 명령은 즉시 실행되지만 아직 commit되지 않는다.
        var updated = await quotaRepository.TryReserveAsync(
            spaceId,
            requestedBytes,
            transactionCancellationToken);
        if (!updated)
        {
            return Result.Fail("Quota exceeded.");
        }

        // EF Core 리포지토리는 변경을 추적한다.
        await uploadRepository.AddAsync(upload, transactionCancellationToken);

        // 추적 변경을 DB에 보내고, 성공 Result가 반환되면 executor가 commit한다.
        var saveResult = await unitOfWork.SaveChangesAsync(
            transactionCancellationToken);
        return saveResult.IsSuccess
            ? Result.Ok()
            : Result.Fail(saveResult.Errors);
    },
    cancellationToken: cancellationToken);
```

콜백이 실패 Result를 반환하거나 예외·취소로 종료되면 Dapper 명령과 EF Core 저장을
모두 rollback한다. `SaveChangesAsync` 성공은 transaction commit을 의미하지 않는다.

EF repository는 호출 사이에 저장 대상·도메인 객체·트랜잭션을 기억하지 않는다.
조회로 얻은 Core snapshot을 변경한 UseCase는 `UpdateAsync(user, expectedVersion)`로
EF 변경을 등록하고 UnitOfWork를 직접 호출한다. `expectedVersion`은 도메인 수정 전
조회한 버전이다. 여러 repository가 등록한 변경도 같은 저장 단위에서 반영된다.

각 execution-strategy 시도가 종료되고 transaction이 dispose되면 executor가
`ChangeTracker.Clear()`를 호출한다. callback 안의 조회·변경 등록·여러 저장 사이에는
추적을 유지하며, 중첩 호출을 거부할 때 외부 transaction의 추적을 지우지 않는다.

## Outbox 연동 계획

[트랜잭션 수명 설계](../../../../docs/adr/outbox-worker.md#저장과-트랜잭션-수명)에 따라 Executor의 각 실행 시도마다 이벤트 수집 범위를 연다. UnitOfWork는 같은 시도 안에서 새 EventId만 저장한다. 저장되지 않은 이벤트나 저장 실패가 남으면 커밋을 거부한다. 커밋을 확인한 뒤 반영한 이벤트만 원본 객체에서 제거하고, 시도가 끝나면 수집 범위와 EF 추적 상태를 함께 정리한다.

## 저장 오류 변환

저수준 `TrySaveChangesAsync`는 기존 PostgreSQL class 23 제약 오류 분류를 유지한다.
그 결과와 저장 예외를 UnitOfWork에서 다음처럼 변환한다.

| 조건 | 결과 |
|---|---|
| unique `ux_users_normalized_email` | `USER_EMAIL_CONFLICT` |
| unique `ux_users_normalized_user_name` | `USER_NAME_CONFLICT` |
| unique `ux_entries_parent_name_live` | `CONTENT_NAME_CONFLICT` |
| unique `ux_tags_space_name` | `TAG_NAME_CONFLICT` |
| unique `ux_tags_space_auto_tag_key` | `TAG_AUTO_TAG_KEY_CONFLICT` |
| unique `ux_file_tags_file_tag_live` | `FILE_TAG_CONFLICT` |
| 다른 무결성 제약 | 내부 제약 실패 결과 보존 |
| EF optimistic concurrency | `PRECONDITION_FAILED` |
| SQLSTATE class 08/53, 57P01–57P04 또는 알려진 Npgsql transport/timeout | `DEPENDENCY_UNAVAILABLE` |
| 취소·예상 밖 예외 | 그대로 전파 |

이 변환은 저장 단계에 적용된다. 트랜잭션 시작·commit·rollback 예외 처리 계약은 유지한다.

## 조회 기준

JOIN, CTE, window function을 사용하는 복잡한 SQL이라도 단일 `SELECT` 하나라면 보통
명시적 transaction이 필요하지 않다. 다음 경우에만 transaction executor를 사용한다.

- 여러 조회가 동일한 스냅샷을 봐야 하는 경우
- `SELECT ... FOR UPDATE` 등 row lock이 필요한 경우
- 조회 결과를 기준으로 Dapper 또는 EF Core 변경을 수행하는 경우
- 여러 변경과 Outbox append를 함께 확정해야 하는 경우

불필요하게 긴 조회 transaction은 snapshot과 lock을 오래 유지할 수 있으므로 피한다.

## Execution strategy와 외부 I/O

수동 transaction 전체는 `AppDbContext.Database.CreateExecutionStrategy()`가 실행한다.
재시도 전략이 활성화되면 콜백 전체가 다시 실행될 수 있으므로 콜백에는 동일 DB의
재실행 가능한 작업만 둔다.

Redis, 파일시스템, object storage, 외부 API, 메시지 브로커 직접 발행은 콜백에 넣지
않는다. DB 변경과 후속 메시지 전달을 결합해야 하면 Outbox를 같은 transaction에서
저장한다.

중첩 transaction, ambient `TransactionScope`, 분산 transaction은 지원하지 않는다.
