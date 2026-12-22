# Trash Repository

휴지통 요청·조회·처리, 보존 기간 만료, 관리자 재시작과 영구 삭제 후 정리에 쓰는 PostgreSQL 계약이다. [Trash 유즈케이스](../use-cases/trash-use-cases.md#core-구현-계약) · [콘텐츠 테이블](../../.llm/database/content.md#trash_operations) · [공통 Repository 계약](persistence-repositories.md#공통-계약)

RP-69~81을 모두 구현하고 DI에 등록했다. [PostgreSQL 통합 테스트 명세](../tests/infrastructure/trash-repository-integration-test-cases.yaml)로 검증한다. 이 포트를 쓰는 유즈케이스의 [DI 연결](#후속-포트)은 남아 있다.

## 유즈케이스별 포트

| 유즈케이스 | 트랜잭션과 호출 순서 |
|---|---|
| TR-01 목록 | 잠금 없이 RP-76 → 원래 부모들의 조상 일괄 조회 → Core가 보존 기한 계산 |
| TR-02~04 요청 | 쓰기 트랜잭션에서 Mount 잠금과 대상 확인 → RP-74 → 기존 작업이 없고 요청 가능하면 작업 등록과 루트 변경 → TRASH·PURGE만 RP-78 → 저장 |
| TR-05 작업 조회 | 잠금 없이 RP-73 → Core가 요청자와 `OPERATIONS_MANAGE` 판정 |
| TR-07 자동 영구 삭제 | RP-77로 후보 조회 → 후보마다 별도 트랜잭션에서 Mount 잠금과 상태·기한 재확인 → RP-74 → 새 PURGE를 만드는 경우 RP-78까지 TR-04와 같은 흐름 |
| TR-09 정리 | 한 트랜잭션에서 RP-80 → `IShareLinkCleaner.DeleteForPurgedContentAsync` → RP-81 → 저장 |
| TR-10 관리자 목록 | 잠금 없이 RP-75로 모든 Space의 실패 작업 조회 |
| TR-11 관리자 재시작 | 쓰기 트랜잭션에서 RP-69 → `Restart` → `TryUpdateAsync`가 성공하고 변경한 경우에만 RP-79 → 저장 |

### TR-06 작업 처리

| TR-06 단계 | 트랜잭션 | 포트 호출 순서 |
|---|---|---|
| 점유 | 쓰기 트랜잭션 | RP-69(트랜잭션 밖) → `PENDING`이면 RP-70 → 작업의 조건부 갱신 → 저장 |
| 루트 확인 | 없음 | 루트로 RP-30 또는 RP-36 |
| batch | batch마다 쓰기 트랜잭션 | RP-72 → 항목마다 RP-35·37 `UpdateAsync` → 작업의 조건부 갱신 → 저장 |
| 완료 | 쓰기 트랜잭션 | 작업의 조건부 갱신 → 루트로 RP-35·37 `UpdateAsync` → RP-71로 대기 작업 잠금 → 작업별 RP-64 확인 → 재요청이 허용된 작업의 이벤트 수집 → 저장 |

PURGE는 batch를 두 트랜잭션으로 나누고 그 사이에 저장소 객체를 지운다. 작업의 조건부 갱신은 [TrashOperationWriter](../../src/CloudSharp.Infrastructure/Persistence/Repositories/Trash/TrashOperationWriter.cs)가 맡는다. 관찰한 상태와 점유자가 그대로일 때만 1행을 바꾸고, 0행이면 TR-06이 lease 상실로 본다. 복구(TR-08)가 쓰는 잠금 조회는 [RP-65](worker-job-repositories.md#업무-복구용-조회)다.

## 저장소 계약

| ID | 작업·Core 포트 | 결과와 계약 | 현황 |
|---|---|---|---|
| RP-69 | 작업 조회 · [ITrashOperationReader](../../src/CloudSharp.Core/Abstractions/Persistence/Trash/ITrashOperationReader.cs) `ReadAsync(작업 PublicId)` | Space 범위 없이 작업과, 이벤트에 쓰는 대상·Space·Mount·요청자 PublicId를 `TrashOperationSnapshot`으로 읽는다. 없으면 `null`이다. | 구현 |
| RP-70 | 앞선 하위 작업 확인 · 같은 포트 `HasEarlierUnfinishedDescendantAsync` | 같은 Mount에서 먼저 만든 `COMPLETED` 이외 작업 중 루트가 지정 작업의 폴더 아래에 있는 것이 있으면 `true`다. 파일 대상은 조회 없이 `false`다. | 구현 |
| RP-71 | 기다리는 작업 조회 · 같은 포트 `ReadWaitingOnAsync` | 같은 Mount에서 나중에 만든 `PENDING` 폴더 작업 중 지정 작업의 루트를 트리 안에 품은 것을 모두 읽는다. 활성 트랜잭션에서 작업 ID 오름차순으로 `FOR NO KEY UPDATE` 잠금을 잡는다. | 구현 |
| RP-72 | 하위 항목 batch 조회 · [ITrashTreeReader](../../src/CloudSharp.Core/Abstractions/Persistence/Trash/ITrashTreeReader.cs) `ReadBatchAsync` | 작업 유형별로 [아직 바꾸지 않은 항목](#남은-항목)을 batch 크기까지 `Folder`·`File` snapshot으로 읽는다. 루트는 넣지 않는다. 남은 항목이 없으면 빈 batch다. | 구현 |

### 후속 포트

| ID | Core 포트와 입력 | 성공 결과 |
|---|---|---|
| RP-73 | [ITrashOperationReader](../../src/CloudSharp.Core/Abstractions/Persistence/Trash/ITrashOperationReader.cs) `ReadAsync(spaceId, operationPublicId)` | 해당 Space의 `TrashOperationSnapshot` 또는 `null` |
| RP-74 | 같은 포트 `FindUnfinishedAsync(mountId, targetEntryId, operationType)` | 같은 대상·유형의 미완료 `TrashOperationSnapshot` 또는 `null` |
| RP-75 | 같은 포트 `ReadFailedPageAsync(cursor, limit)` | 실패 작업과 Space·Mount PublicId를 담은 `FailedTrashOperationReadPage` |
| RP-76 | [ITrashListReader](../../src/CloudSharp.Core/Abstractions/Persistence/Trash/ITrashListReader.cs) `ReadPageAsync(spaceId, mountId, cursor, limit, type, sort, descending)` | 휴지통 루트의 `TrashListReadPage` |
| RP-77 | [ITrashRetentionReader](../../src/CloudSharp.Core/Abstractions/Persistence/Trash/ITrashRetentionReader.cs) `ReadExpiredAsync(trashedAtCutoff)` | 기한에 도달한 `TrashRetentionCandidate` 목록 |
| RP-78 | [ITrashOperationAuditWriter](../../src/CloudSharp.Core/Abstractions/Persistence/Trash/ITrashOperationAuditWriter.cs) `RecordRequestAsync(operation)` | 요청 감사 한 건 등록 |
| RP-79 | 같은 포트 `RecordRestartAsync(operation, adminUserId, reason)` | 관리자 재시작 감사 한 건 등록 |
| RP-80 | [IPurgedContentCleaner](../../src/CloudSharp.Core/Abstractions/Persistence/Trash/IPurgedContentCleaner.cs) `DeleteCompletedOperationsAsync(completedAtCutoff)` | 완료 작업 참조 해제와 작업 행 정리 |
| RP-81 | 같은 포트 `DeleteExpiredContentAsync(purgedAtCutoff)` | 보존 기한에 도달한 영구 삭제 항목과 종속 행 정리 |

RP-73~75는 `TrashOperationReader`에 있고, 나머지는 포트마다 구현체를 두어 scoped로 등록했다. 포트를 받는 유즈케이스 생성자는 아직 `internal`이다. DI가 무인자 생성자로 만든 유즈케이스는 유효한 요청에 `DEPENDENCY_UNAVAILABLE`을 반환한다.

### 작업 조회와 중복 확인

- RP-73~77은 [공통 조회 규칙](persistence-repositories.md#공통-계약)에 따라 `ExecuteReadAsync`와 추적 없는 조회를 사용한다. 호출자의 트랜잭션이 있으면 같은 연결에서 읽는다. 취소 토큰은 DB 호출까지 전달한다. 알려진 가용성 장애는 `DEPENDENCY_UNAVAILABLE`로 반환하고 취소·SQL 오류·잘못된 저장값은 전파한다.
- RP-73~75는 [RP-69의 조회 매핑](../../src/CloudSharp.Infrastructure/Persistence/Repositories/Trash/TrashOperationProjection.cs)을 공유한다. 작업의 진행·점유·오류·시각과 대상, Space, Mount 및 요청자 식별자를 복원한다. 시스템 작업은 요청자 양쪽 ID가 `null`이다. **RP-73**은 `space_id`와 작업 `public_id`를 함께 제한한다. 다른 Space와 없는 작업은 모두 성공 값 `null`이다. 요청자·권한·Mount 상태로 거르지 않는다.
- **RP-74**는 지정 Mount에서 `file_id` 또는 `folder_id`가 대상 항목 내부 ID와 일치하고 `operation_type`이 같은 작업을 찾는다. `PENDING`·`PROCESSING`·`FAILED`를 모두 포함한다. `FAILED`는 재시도 소진 여부와 무관하다. 현재 항목의 `trash_operation_id`는 복원 중 원래 TRASH를 가리키므로 대상 판정에 쓰지 않는다.
- RP-74는 호출자가 Mount를 잠근 뒤 사용한다. 별도 점유나 쓰기를 하지 않는다. [부분 유일 인덱스](../../src/CloudSharp.Infrastructure/Persistence/Configurations/TrashOperationConfiguration.cs)는 `PENDING`·`PROCESSING`만 보호한다. 조회 뒤 동시 등록의 최종 판정은 기존 쓰기 경로가 맡는다. 동일 대상·유형의 미완료 작업이 여러 건이면 저장값의 정합성 오류로 `InvalidOperationException`을 전파한다(제안).

### 실패 작업과 휴지통 목록

RP-75·76은 필터를 적용한 뒤 정렬 위치를 기준으로 `limit + 1`건까지 읽는다. 한도는 1~100이다. 다음 행이 있을 때만 마지막 **반환** 행으로 `NextCursor`를 발급한다. 빈 페이지는 빈 목록과 `null`이다. 다음 페이지는 경계 행이 사라져도 토큰의 값보다 뒤에서 시작한다. 형식·필수 값·정렬에 맞지 않는 토큰은 `CURSOR_INVALID`다. 요청자·경로·조회 조건에 묶어 서명하고 검증하는 책임은 API에 있다.

- **RP-75**는 Space·Mount 상태와 무관하게 `status = 'FAILED'`인 작업만 읽는다. 재시도 대기와 소진을 모두 포함한다. `updated_at DESC, public_id DESC`로 정렬하고 두 값을 [KeysetCursor](../../src/CloudSharp.Infrastructure/Persistence/Repositories/KeysetCursor.cs)에 담는다. TR-10은 동률 방향을 명시하지 않아 관리자 파일 목록 RP-43과 같은 내림차순을 제안한다.
- **RP-76·77의 공통 루트 조건**은 `directory_entries.lifecycle_status = 'TRASHED'`이고 현재 `trash_operation_id`가 가리키는 TRASH 작업의 파일 또는 폴더 대상이 그 항목 자신인 것이다. 같은 Mount의 작업과 항목을 연결한다. 함께 처리된 하위 항목은 빠지고, 먼저 따로 휴지통에 들어간 자식은 부모도 휴지통에 있어도 포함한다. 과거 작업이 같은 항목을 가리켜도 현재 참조만 읽는다.
- **RP-76**은 Space와 Mount를 모두 제한하고 `ALL`·`FILE`·`FOLDER`를 적용한다. `TrashRootReadSnapshot`에는 대상 유형·PublicId, 원래 이름, 부모 내부 ID·PublicId(최상위는 둘 다 `null`), 파일 크기(폴더는 `null`), 루트의 `trashed_at`을 담는다. 조상 경로와 `purgeEligibleAt`은 [TR-01](../use-cases/trash-use-cases.md#휴지통-목록-tr-01)이 구성한다.
- **RP-76의 조회 비용.** Mount의 루트를 모아 정렬한다. PostgreSQL은 TRASH 작업마다 대상 항목을 찾거나 Mount의 휴지통 항목을 한 번에 읽는 계획 중 싼 쪽을 고른다. 그래서 큰 폴더 하나가 휴지통에 있어도 그 하위 항목을 모두 읽지 않는다. 부모 PublicId와 파일 크기는 정렬 뒤 한 페이지에만 붙인다. `SIZE` 정렬만 모든 루트의 크기를 먼저 읽는다. Space는 작업의 `space_id`로 확인한다. 항목의 `mount_id`와 `space_id`를 함께 거르면 PostgreSQL이 행 수를 너무 적게 추정해 Mount 전체를 읽는 계획을 고른다. 두 테이블 모두 `(mount_id, space_id)`가 같은 Mount를 참조하므로 결과는 같다. [측정](../../benchmarks/sql/README.md#trash-수명-주기-포트)
- `ALL`은 방향과 무관하게 폴더 다음 파일이다. 그룹 안에서 `TRASHED_AT`은 항목의 `trashed_at`, `NAME`은 `normalized_name`, `SIZE`는 파일의 `size_bytes`와 폴더의 `normalized_name`을 쓴다. 동률에는 항목 PublicId에 같은 방향을 적용한다. 위치 토큰은 정렬 종류·그룹·그룹별 정렬 값·PublicId를 담는다. 폴더의 `SIZE` 토큰도 `NAME` 토큰과 구분한다.
- **RP-77**은 모든 Mount에서 `trashed_at <= trashedAtCutoff`인 루트를 읽는다. 보관된 Space·Mount는 포함하고 `DELETING`·`DELETED` Space는 제외한다. `trashed_at ASC`, 동률에는 항목 `id ASC`(제안)로 정렬한 뒤 batch 한도를 적용한다. 후보는 Space·Mount 내부 ID와 대상 유형·PublicId다. 조회는 행을 점유하지 않는다. [TR-07](../../src/CloudSharp.Core/UseCases/Trash/RetentionPurges/PurgeExpiredTrashUseCase.cs)이 준 기준 시각을 사용하며 실제 PURGE 등록 여부는 잠금 뒤 다시 판단한다. 한도는 포트 인수가 아니라 `Workers:TrashRetention:BatchSize`로 받으며 기본값은 100이다(키와 기본값 모두 제안). 1보다 작으면 시작을 거부한다. 만료된 항목은 부분 인덱스 `idx_entries_trashed_at`으로 찾는다. 부분 인덱스를 쓰려면 상태 조건이 SQL에 상수로 있어야 한다.

## TR-06 조회

- **작업의 앞뒤.** RP-70·71은 `trash_operations.id`로 앞뒤를 가른다. 폴더 대상 요청은 Mount 배타 잠금을 잡은 뒤 ID를 발급하므로, 겹칠 수 있는 두 작업의 ID 순서는 커밋 순서와 같다. 생성 시각은 노드마다 시계가 달라 쓰지 않는다.
- **조상 방향으로 찾는다.** RP-70은 끝나지 않은 작업마다 대상의 부모를 따라 올라가며 지정 폴더를 만나는지 본다. 비용은 트리 크기가 아니라 끝나지 않은 작업 수에 비례한다. RP-71은 지정 작업의 조상 사슬에 걸린 작업만 읽는다.

### 남은 항목

RP-72는 루트에서 아래 폴더만 따라 내려가며 조건에 맞는 항목을 고른다.

| 작업 | 따라 내려가는 폴더 | 고르는 항목 |
|---|---|---|
| TRASH | `ACTIVE`, 이 작업이 넣은 `TRASHED` | `ACTIVE` |
| RESTORE | `ACTIVE`, 원래 TRASH 작업의 `TRASHED` | 원래 TRASH 작업의 `TRASHED` |
| PURGE | `TRASHED`, `PURGING` | `TRASHED`, 이 작업의 `PURGING` 파일, 하위가 모두 `PURGED`인 이 작업의 `PURGING` 폴더 |

- **cursor를 쓰지 않는다(제안).** 바꾼 항목은 상태나 작업 참조가 달라져 조건에서 빠진다. 그래서 매번 처음부터 찾아도 남은 항목만 나오고, 중단하거나 lease를 넘겨받은 뒤에도 같은 결과가 된다. `NextCursor`는 늘 `null`이다.
- **비용.** batch마다 이미 지나온 폴더를 다시 훑으므로, 드는 비용이 열린 폴더 수에 비례한다. 폴더 5,000개 트리를 끝까지 훑는 최악의 batch가 11ms(버퍼 30,468)였다. 한 폴더에 파일이 5만 개 있어도 이미 처리한 파일은 인덱스에서 건너뛰어 0.5ms 안팎이다. [측정](../../benchmarks/sql/README.md#trash-포트) 폴더가 수만 개인 트리의 전체 처리 시간은 P2-09 시험에서 재고, 길면 cursor에 마지막 폴더를 담는다.
- **batch 크기.** `Workers:Trash:BatchSize`이며 기본값은 100(제안)이다. 1보다 작으면 시작을 거부한다.
- **깊이.** 폴더는 100단계까지이므로 정상 트리는 모두 읽는다. 저장값이 손상돼 부모가 순환해도 100단계에서 멈춘다.
- **인덱스.** 폴더는 `idx_entries_child_folders`로 따라가고 항목은 `ux_entries_parent_name_live`(TRASH)와 `idx_entries_parent_status`(RESTORE·PURGE)로 고른다. 부분 인덱스를 쓰려면 `entry_type`과 상태 조건이 SQL에 상수로 있어야 하므로 매개변수로 바꾸지 않는다.

## 감사 기록과 보존 정리

RP-78~81은 호출자의 활성 트랜잭션이 필요하다. 없으면 `InvalidOperationException`을 던진다. 저장소는 자체 트랜잭션을 열거나 `SaveChangesAsync`·커밋을 호출하지 않는다. 감사와 정리 모두 실패하면 호출자가 해당 트랜잭션을 롤백한다.

### 요청과 재시작 감사

[감사 도메인](../../.llm/domains/audit-event.md)과 [audit_events 설계](../../.llm/database/integration-operations.md#audit_events)를 따른다. 테이블은 [감사 EF 설정](../../src/CloudSharp.Infrastructure/Persistence/Configurations/AuditEventConfiguration.cs)이 매핑한다. 공통 감사 포트와 조회는 P3-10에서 만든다.

| 계약 | 등록 시점 | 행위자와 감사 내용 |
|---|---|---|
| RP-78 | TR-02·04·07에서 새 작업과 루트 변경을 등록한 뒤 | `RequestedByUserId`가 있으면 `USER`와 그 사용자의 내부 ID·PublicId, 시스템 PURGE면 `SYSTEM`과 사용자 ID 두 개 모두 `null`. 작업 유형은 TRASH 또는 PURGE다. |
| RP-79 | TR-11이 FAILED 작업의 조건부 재시작에 성공한 뒤 | `USER`와 `adminUserId`, 관리자의 PublicId, 검증된 `reason`을 남긴다. 원래 요청자와 관리자를 구분한다. |

- 두 메서드는 기존 행을 수정하지 않고 시도당 한 건을 추가 등록한다. `event_id`는 독립 UUIDv7이고 `source_event_id`는 `null`, `outcome`은 `SUCCESS`다. 요청과 재시작의 감사 유형을 구분하고 Space 내부 ID·PublicId, Mount PublicId, 작업 유형·PublicId, 대상 유형·PublicId와 발생 시각을 보존한다. 감사 자체로 추가 Outbox 이벤트를 만들지 않는다.
- [새 작업 등록](../../src/CloudSharp.Core/UseCases/Trash/TrashRequestSupport.cs) 시 작업 행은 아직 저장 전이고 snapshot에 요청자 PublicId가 없을 수 있다. 작업과 대상은 전달된 snapshot을 쓰고, 행위자 PublicId는 사용자 내부 ID로 확인한다. [TR-07](../../src/CloudSharp.Core/UseCases/Trash/RetentionPurges/PurgeExpiredTrashUseCase.cs)은 `Location`을 생략하므로 누락된 Space·Mount PublicId를 두 내부 ID로 확인한다. 재시작은 전달받은 변경 후 snapshot과 관리자 ID를 쓴다. 원본 작업을 정리해도 감사 이력은 유지한다.
- 허용한 필드만 기록하고 토큰·비밀번호·인증 헤더·파일 본문을 담지 않는다. 복원·기존 작업 반환·조건부 갱신 거절·PURGE 완료 시 감사 포트를 생략하는 것은 Core의 책임이다.

필드 배치는 다음과 같다(제안). P3-10에서 다른 감사 유형과 함께 확정한다.

| 열 | 값 |
|---|---|
| `event_type` | 요청은 `TRASH_OPERATION_REQUESTED`, 재시작은 `TRASH_OPERATION_RESTARTED` |
| `subject_type`·`subject_public_id` | 작업 대상의 유형(`FILE`·`FOLDER`)과 PublicId. 작업 행이 정리된 뒤에도 대상으로 이력을 찾을 수 있다. |
| `metadata_json` | `mountPublicId`, `operationPublicId`, `operationType`. 재시작에는 `reason`을 더한다. |
| `occurred_at` | 요청은 작업의 생성 시각, 재시작은 작업의 마지막 변경 시각 |
| `request_id`·`trace_id`·`ip_address_hash`·`user_agent_summary` | 비워 둔다. 요청 문맥을 전달하는 방법은 P3-10에서 정한다. |

### 완료 작업과 영구 삭제 항목 정리

[TR-09 호출 코드](../../src/CloudSharp.Core/UseCases/Trash/Cleanups/CleanupPurgedContentUseCase.cs)가 한 번 읽은 시각에서 작업 보존 기간(기본 14일)과 항목 보존 기간(기본 30일)을 각각 뺀다. 포트는 받은 UTC 기준 시각을 포함해 비교한다. [외래 키 순서](../../.llm/database/content.md#관계-생성삭제-순서)에 맞춰 같은 트랜잭션의 앞선 정리 결과를 다음 단계에서 볼 수 있도록 집합 단위 SQL을 실행한다.

1. **RP-80**은 `status = 'COMPLETED'`이고 `completed_at <= completedAtCutoff`인 작업 중 참조 항목이 없거나 전부 `PURGED`인 작업만 고른다. 한 항목이라도 다른 상태이면 해당 작업과 모든 참조를 그대로 둔다. 선택한 작업을 가리키는 `PURGED` 항목의 `trash_operation_id`를 먼저 `null`로 바꾼 뒤 작업을 삭제한다. 항목의 보존 기한은 이 단계에서 검사하지 않는다. `FAILED`도 `completed_at`이 있으므로 시각만으로 삭제하지 않는다.
2. **공유 링크 정리**는 [IShareLinkCleaner](../../src/CloudSharp.Core/Abstractions/Persistence/ShareLinks/IShareLinkCleaner.cs)가 맡는다. TR-09가 RP-81과 같은 항목 기준 시각을 넘긴다. RP-81은 공유 링크의 별도 보존 정책을 실행하지 않는다. TR-09가 쓰는 `DeleteForPurgedContentAsync`는 구현했다. 파일 대상과 폴더 대상을 두 문장으로 나눠 지우므로, 비용이 전체 링크 수가 아니라 정리할 항목 수에 비례한다. 같은 포트의 `DeleteEndedAsync`(SH-14)가 아직 없어 포트를 DI에 등록하지 않았다.
3. **RP-81**은 `PURGED`이고 `purged_at <= purgedAtCutoff`인 항목을 대상으로 한다. 보존할 작업·공유 링크가 대상으로 참조하거나 남겨야 할 자식이 있으면 그 항목과 필요한 상위 경로는 다음 실행까지 보존한다(제안). 삭제할 수 있는 항목을 먼저 확정하고 그 항목에 대해서만 종속 행을 정리한다.
4. 파일의 `latest_metadata_analysis_id`·`latest_thumbnail_analysis_id`를 비운 뒤 `file_analyses`와 `file_tags`를 정리한다. `directory_entries`는 상위와 하위를 한 문장으로 지우고 `files`·`folders` 행은 CASCADE로 함께 지운다. 부모 참조의 RESTRICT는 문장이 끝날 때 검사하므로 깊이별로 나누지 않는다. 다른 파일과 공유하는 `tags`, 감사 기록, Outbox는 보존한다. 실제 객체 삭제와 사용량 해제는 TR-06의 책임이다.

RP-81은 삭제할 항목 수에 비례하는 시간이 든다. 하루치 3,000개에 0.7초, 밀린 33,000개에 8.2초였고 대부분이 행마다 도는 외래 키 확인이다. [측정](../../benchmarks/sql/README.md#trash-수명-주기-포트) 한 번에 지우는 건수의 한도는 두지 않는다. 그래서 십만 건 넘게 밀리면 명령 제한 시간(기본 30초)에 걸릴 수 있다.

대상이 없거나 같은 기준으로 재실행하면 변경 없이 성공한다. 동시 변경으로 외래 키 등 제약을 위반하면 오류를 숨기지 않는다. 한 단계의 실패로 앞선 참조 해제나 링크 삭제만 남지 않도록 전체를 롤백한다.

## 검증 기준

PostgreSQL 통합 테스트로 다음을 확인한다. [명세](../tests/infrastructure/trash-repository-integration-test-cases.yaml)

- **작업.** 상태·시도 수·cursor·lease·오류 코드와 이벤트용 PublicId를 복원한다. 요청자가 없는 작업도 읽는다.
- **대기.** 깊이와 관계없이 먼저 만든 `PENDING`·`PROCESSING`·`FAILED` 작업을 찾는다. 끝난 작업, 나중에 만든 작업, 트리 밖이나 다른 Mount의 작업은 무시한다. RP-71은 나중에 만든 `PENDING` 작업 중 루트를 품은 것만 돌려준다.
- **남은 항목.** 따로 휴지통에 들어간 하위 트리로 내려가지 않는다. 복원은 원래 작업의 항목만 고른다. 영구 삭제는 하위가 모두 `PURGED`가 된 폴더만 고른다. batch 크기를 지키고, 저장하지 않은 snapshot의 변경은 다음 조회에 나오지 않는다. 파일 루트는 빈 batch다.
- **후속 조회(RP-73~77).** Space 격리, 유형별 미완료 작업, 실패·휴지통 페이지의 경계와 잘못된 위치 토큰, 현재 참조로 판정한 루트, 만료 시각과 보관 상태를 확인한다.
- **후속 쓰기(RP-78~81).** 감사의 행위자와 원자성, 완료 작업의 전체 참조 조건, 정리 순서·재실행·롤백을 독립 연결에서 실제 행으로 확인한다.
