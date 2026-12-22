# Trash Repository

Worker가 휴지통 작업을 처리할 때(TR-06) 쓰는 PostgreSQL 조회 계약이다. 작업 조회, 앞선 작업 대기, 하위 항목의 batch 조회를 다룬다. [Trash 유즈케이스](../use-cases/trash-use-cases.md#core-구현-계약) · [콘텐츠 테이블](../../.llm/database/content.md#trash_operations) · [공통 Repository 계약](persistence-repositories.md#공통-계약)

RP-69~72를 구현하고 DI에 등록했다. 요청·조회·목록·보존·관리자 유즈케이스(TR-01~05·07·09~11)가 쓸 조회는 아직 골격이며, 해당 유즈케이스를 연결할 때 이 문서에 더한다.

## 유즈케이스별 포트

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

`ITrashOperationReader`의 나머지 메서드(TR-02~05·10·11용)는 `NotImplementedException`을 던진다. 이 유즈케이스들은 포트를 받는 생성자가 `internal`이라 DI가 무인자 생성자로 만들고, 포트가 등록된 지금도 `DEPENDENCY_UNAVAILABLE`을 반환한다. 연결할 때 메서드를 먼저 구현한다.

## 조회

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

## 검증 기준

PostgreSQL 통합 테스트로 다음을 확인한다. [명세](../tests/infrastructure/trash-repository-integration-test-cases.yaml)

- **작업.** 상태·시도 수·cursor·lease·오류 코드와 이벤트용 PublicId를 복원한다. 요청자가 없는 작업도 읽는다.
- **대기.** 깊이와 관계없이 먼저 만든 `PENDING`·`PROCESSING`·`FAILED` 작업을 찾는다. 끝난 작업, 나중에 만든 작업, 트리 밖이나 다른 Mount의 작업은 무시한다. RP-71은 나중에 만든 `PENDING` 작업 중 루트를 품은 것만 돌려준다.
- **남은 항목.** 따로 휴지통에 들어간 하위 트리로 내려가지 않는다. 복원은 원래 작업의 항목만 고른다. 영구 삭제는 하위가 모두 `PURGED`가 된 폴더만 고른다. batch 크기를 지키고, 저장하지 않은 snapshot의 변경은 다음 조회에 나오지 않는다. 파일 루트는 빈 batch다.
