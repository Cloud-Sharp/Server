# Trash 유즈케이스

CloudSharp Production v1에서 파일·폴더를 휴지통으로 옮기고, 복원하고, 영구 삭제하는 TrashOperation 유즈케이스를 다룬다. 휴지통 목록, 작업 요청과 조회, 작업을 처리하는 Worker, 보존 기간이 지난 항목의 자동 영구 삭제와 메타데이터 정리가 대상이다. 휴지통에 들어간 항목의 상세·목록·검색·원문 접근 규칙은 [Folder](folder-use-cases.md)·[File](file-use-cases.md)·[Content](content-use-cases.md) 유즈케이스가 맡고, 이 문서는 그 상태를 바꾸는 쪽을 다룬다. [TrashOperation 도메인 설계](../../.llm/domains/trash-operation.md) · [휴지통 파이프라인](../../.llm/pipeline/trash.md) · [휴지통 API 설계](../../.llm/api/trash-tags.md#1-endpoint-목록) · [콘텐츠 테이블](../../.llm/database/content.md#trash_operations) · [권한 계약](../../contracts/permissions/README.md#휴지통태그공유-endpoint) · [휴지통 행위 코드](../../src/CloudSharp.Core/Domain/DirectoryEntries/DirectoryEntry.cs)

Core의 `TrashOperation`과 요청·처리·복구 유즈케이스, [PostgreSQL 쓰기 저장소](../../src/CloudSharp.Infrastructure/Persistence/Repositories/Trash/TrashOperationWriter.cs)와 [Outbox 적재](../events/trash-operation-events.md#저장-경로)를 구현했다. [`trash` 그룹의 처리기](worker-job-use-cases.md#업무별-호출)가 TR-06을, 주기 Worker가 TR-08을 부르며, 저장소 삭제 어댑터가 등록되면 [그룹이 열린다](../adr/consumer-group-execution.md#활성화-조건). 나머지 유즈케이스의 조회 포트와 endpoint가 남아 있다. Folder·File 유즈케이스가 이 문서로 넘긴 결정(요청의 잠금 방식, 복원 중간 상태, 복원 깊이 초과 오류, 휴지통 API의 Mount 권한, `TRASH_OPERATION_CONFLICT` 조건)과 [휴지통 파이프라인의 미결 항목](../../.llm/pipeline/trash.md#9-미결-항목)을 여기서 정한다. `.llm` 설계에 없거나 설계와 다르게 정한 동작은 [휴지통 기본값](#휴지통-기본값)에 고르지 않은 대안과 함께 모았고, 본문에서는 해당 규칙 뒤에 "(기본값 N)"을 붙였다. 기본값은 모두 확정했고 `.llm` 설계와 Folder·File·Content 유즈케이스에 반영했다. [선행 변경](#선행-변경)에 관련 구현 범위를 정리했다.

## 공통 규칙

- `S`는 `/api/v2/spaces/{spacePublicId}`, `M`은 `S/mounts/{mountPublicId}`, `O`는 `S/trash-operations/{operationPublicId}`다. 사용자 유즈케이스의 행위자는 활성 계정의 Session 사용자다. 설계상 MCP도 휴지통 목록(`files:read`)과 작업 요청·조회(`files:write`)에 허용되지만 연결은 후속 작업이다. Worker 유즈케이스의 행위자는 시스템이다.
- **인가(기본값 1).** 휴지통 목록과 작업 요청은 Mount 경로(`GET M/trash`, `POST M/trash-operations`)에 둔다. `MountAuthorizationFilter`가 Mount 유효 권한을 확인하므로 `PRIVATE` Mount와 권한 덮어쓰기가 반영된다. 목록에는 `FILES_READ`, 요청에는 `FILES_WRITE`가 필요하며, 권한 부족은 미존재와 같은 404로 마스킹한다(`maskPermissionDenied: true`). 목록은 Space와 Mount가 `ACTIVE`·`ARCHIVED`일 때, 요청은 둘 다 `ACTIVE`일 때 허용한다.
- **작업 조회의 인가.** `GET O`는 Space 경로에 그대로 둔다. `SpaceAuthorizationFilter`가 요구 권한 없이 Space 기본 접근 자격만 확인하고(`ACTIVE`·`ARCHIVED`), 유즈케이스가 작업 snapshot으로 요청자 본인인지 또는 Space 유효 권한에 `OPERATIONS_MANAGE`가 있는지 확인한다. 둘 다 아니면 404다. 본인 작업에도 `FILES_WRITE`를 다시 요구하지 않는다. [작업 요청자 조건](../../.llm/auth/authorization.md#51-본인-탈퇴와-작업-요청자-조건)
- **관리자(기본값 17).** TR-10·11은 `/api/v2/admin/**`의 관리자 공통 정책(`SystemAdminSessionOnly`, 변경 사유 `reason` 필수, AuditEvent 기록)을 따른다. [관리자 API](../../.llm/api/admin-internal.md#31-실패한-휴지통-작업)
- **대상.** 작업 대상은 파일 하나 또는 폴더 하나이며, 폴더 대상은 그 아래 트리 전체를 한 작업으로 처리한다. 대상 PublicId는 경로의 Mount 안에서만 해석한다. 다른 Mount·Space의 항목과 `target.type`과 종류가 다른 항목은 미존재와 같은 404다. 복원 목적지도 같은 Mount 안에서만 고른다.
- **수명 주기.** 요청은 루트(작업 대상)만 즉시 중간 상태로 바꾸고 작업을 등록한다. Worker가 하위 항목을 batch로 처리한 뒤 루트를 마지막에 최종 상태로 바꾼다. 쓰기와 원문 접근은 대상과 조상이 모두 `ACTIVE`여야 하므로, 처리하는 동안 루트의 중간 상태가 트리 전체를 막는다.

```mermaid
stateDiagram-v2
    ACTIVE --> TRASHING: TRASH 요청
    TRASHING --> TRASHED: Worker
    TRASHED --> RESTORING: RESTORE 요청 (기본값 4)
    RESTORING --> ACTIVE: Worker
    TRASHED --> PURGING: PURGE 요청
    PURGING --> PURGED: 저장소 삭제 뒤 Worker
```

| 항목 상태 | 이름 점유 | 휴지통 목록(TR-01) | 받는 작업 | 그 밖의 작업 요청 |
|---|---|---|---|---|
| `ACTIVE` | 점유 | 나오지 않음 | TRASH | 409 `TRASH_INVALID_STATE` |
| `TRASHING` | 점유 | 나오지 않음 | 없음 | 409 `TRASH_OPERATION_CONFLICT` |
| `TRASHED` | 점유하지 않음 | 루트만 나옴 | RESTORE, PURGE | 409 `TRASH_INVALID_STATE` |
| `RESTORING`(기본값 4) | 점유 | 나오지 않음 | 없음 | 409 `TRASH_OPERATION_CONFLICT` |
| `PURGING`·`PURGED` | 점유하지 않음 | 나오지 않음 | 없음 | 404 `RESOURCE_NOT_FOUND` |

같은 대상에 같은 유형의 끝나지 않은 작업이 있으면 표와 관계없이 그 작업을 반환한다. `RESTORING`은 `TRASHING`과 같이 다룬다. 부모 위치의 목록에 `lifecycleStatus`와 함께 나오고 상세는 200이며, 하위 목록·쓰기·원문 접근은 409다. 검색 조건에는 더하지 않는다(기본값 4).

- **작업 참조.** 항목의 `trash_operation_id`는 그 항목을 지금의 휴지통 상태로 만든 TRASH 작업, 또는 영구 삭제 중인 PURGE 작업을 가리킨다. TRASH는 루트와 하위 항목에 같은 작업을 기록하고, 복원이 끝나면 지운다. `RESTORING` 동안에는 TRASH 작업을 그대로 둔다.
  - **휴지통 루트**는 `TRASHED`이면서 이 참조가 가리키는 작업의 대상이 자신인 항목이다. 루트보다 먼저 따로 휴지통에 들어간 하위 항목은 자신의 작업을 가리키므로 따로 루트가 된다.
- **끝나지 않은 작업.** `COMPLETED`가 아닌 작업이다. 재시도를 기다리거나 소진된 `FAILED` 작업도 포함한다. 끝나지 않은 작업의 루트는 중간 상태(`TRASHING`·`RESTORING`·`PURGING`)에 있다.
- **작업 겹침(기본값 2).** 진행 중인 작업은 다른 요청 때문에 멈추지 않는다. 대상이나 그 조상이 중간 상태이면 새 작업은 409 `TRASH_OPERATION_CONFLICT`다. 같은 대상·같은 유형이면 진행 중인 작업을 반환한다. 폴더 대상 아래에 끝나지 않은 작업이 있으면 요청은 받아 루트를 바로 중간 상태로 바꾸고, Worker는 그 앞선 작업들이 끝난 뒤에 처리를 시작한다. 그래서 동시에 처리되는 작업의 트리는 겹치지 않고, Worker는 Mount 행을 잠그지 않는다.
- **작업 상태.** `PENDING → PROCESSING → COMPLETED | FAILED`, `FAILED → PENDING`(Worker 재시도)이다. 실패는 작업 단위의 `status`·`lastErrorCode`로만 남기며 항목별 실패 수는 없다. 사용자의 재시도·취소 API는 없다(기본값 13).
- **보존 기간(기본값 16).** 휴지통 보존 기간은 배포 설정(typed options)이며 기본 30일, 허용 범위는 1~3650일이다([기획서 12.2](../../.llm/%EB%B0%B1%EC%97%94%EB%93%9C%20%ED%94%84%EB%A1%9C%EB%8D%95%EC%85%98%20%EC%8B%A0%EA%B7%9C%20%EA%B5%AC%EC%B6%95%20%EA%B8%B0%ED%9A%8D%EC%84%9C.md#122-가용성과-복구)). 범위를 벗어나면 서버가 시작하지 않는다. `purgeEligibleAt`은 저장하지 않고 루트의 `trashedAt`에 현재 보존 기간을 더해 계산한다. 그래서 설정을 바꾸면 이미 휴지통에 있는 항목에도 적용되며, 기간을 줄이면 다음 TR-07 실행에서 새 기준을 넘은 루트가 한꺼번에 영구 삭제된다.

## 유즈케이스 목록

| ID | 유즈케이스 | 사용 주체 | API | 행위자·조건 | 성공 결과 |
|---|---|---|---|---|---|
| TR-01 | 휴지통 목록 조회 | API | `GET M/trash`(기본값 1) | `FILES_READ` | 200, `items`, `nextCursor` |
| TR-02 | 휴지통으로 이동 요청 | API | `POST M/trash-operations`, `operationType: TRASH` | `FILES_WRITE`, 활성 Space·Mount, `Idempotency-Key` | 202, 작업, `Location: O` |
| TR-03 | 복원 요청 | API | `POST M/trash-operations`, `operationType: RESTORE` | TR-02와 같다 | 202, 작업, `Location: O` |
| TR-04 | 영구 삭제 요청 | API | `POST M/trash-operations`, `operationType: PURGE` | TR-02와 같다 | 202, 작업, `Location: O` |
| TR-05 | 작업 조회 | API | `GET O` | Space 기본 접근 자격, 본인 요청 또는 `OPERATIONS_MANAGE` | 200, 작업 |
| TR-06 | 작업 처리 (내부) | Worker | 없음. `TrashOperationRequested`로 만든 Worker Job | 시스템 | 하위 항목 처리, 루트 최종 전이, 작업 `COMPLETED` |
| TR-07 | 보존 기간 만료 영구 삭제 (내부) | Worker | 없음. 주기 Worker | 시스템 | 보존 기간이 지난 루트의 PURGE 작업 |
| TR-08 | 작업 재시도·복구 (내부) | Worker | 없음. 주기 Worker | 시스템 | 실패 작업 재시도, lease 만료·전달 누락 작업 재전달 |
| TR-09 | 영구 삭제 항목 정리 (내부) | Worker | 없음. 주기 cleanup job | 시스템 | `PURGED` 메타데이터와 끝난 작업의 hard delete |
| TR-10 | 실패 작업 조회 (관리자) | API | `GET /api/v2/admin/trash-operations` | `SYSTEM_ADMIN` | 200, `items`, `nextCursor` |
| TR-11 | 작업 재시작 (관리자) | API | `POST /api/v2/admin/trash-operations/{operationPublicId}/retry` | `SYSTEM_ADMIN`, `reason`, `FAILED` 작업 | 200, 작업 |

파일·폴더의 `DELETE` endpoint는 두지 않는다. 휴지통 이동·복원·영구 삭제는 세 유형을 받는 작업 생성 endpoint 하나로만 하며, 파일 하나도 같은 비동기 흐름으로 처리한다. 요청 직후 대상이 중간 상태가 되므로, 화면은 Worker를 기다리지 않고 바로 반영할 수 있다. 구현은 기획서 로드맵의 trash·purge(P2-09, P0)에 맞추며, Folder·File metadata(P2-02)와 Outbox(P1-07) 뒤에 진행한다. 공유 링크 폐기는 작업과 같은 트랜잭션에서 저장한다. 파생 자산 삭제와 감사 기록은 관련 포트 구현이 남아 있다.

## 휴지통 목록 (TR-01)

- **루트만.** 경로 Mount의 휴지통 루트만 담는다. 하위 항목은 루트와 함께 처리되므로 따로 나오지 않고, 처리 중인 `TRASHING`·`RESTORING`·`PURGING` 항목도 나오지 않는다. 휴지통 루트는 TRASH 작업의 대상이므로 저장소는 `trash_operations`를 기준으로 읽는다. 그래서 휴지통 트리의 크기가 아니라 루트 수에 비례해 읽는다.
- **항목.** `targetType`, `targetPublicId`, `name`, `originalParentFolderPublicId`, `ancestors`, `sizeBytes`, `lifecycleStatus`, `trashedAt`, `purgeEligibleAt`을 담는다. `ancestors`와 `sizeBytes`는 API 설계에 더한 필드다(기본값 8). 내부 ID, 요청자, 작업 PublicId는 담지 않는다.
  - `originalParentFolderPublicId`는 휴지통에 들어갈 때의 부모이며 Mount 최상위는 null이다. 휴지통 항목은 옮겨지지 않으므로 현재 부모와 같다.
  - `ancestors`는 그 부모 폴더의 조회 시점 위치이며 규칙은 [Folder 상세](folder-use-cases.md#조회)와 같다. 부모 폴더는 그 뒤 이름이 바뀌거나 옮겨졌을 수 있고 휴지통에 들어갔을 수도 있다. 부모가 휴지통에 있으면 원래 위치로는 복원할 수 없다(TR-03).
  - `sizeBytes`는 파일 크기이며 폴더는 null이다. 하위 트리의 크기를 합하지 않는다.
  - `lifecycleStatus`는 늘 `TRASHED`지만 API 설계의 필드이므로 남긴다. `purgeEligibleAt`은 [보존 기간](#공통-규칙)으로 계산한다.
- **query.** `type`(`ALL`·`FILE`·`FOLDER`, 기본 `ALL`), `sort`(`TRASHED_AT`·`NAME`·`SIZE`, 기본 `TRASHED_AT`), `direction`(`ASC`·`DESC`, 기본 `DESC`), `limit`, `cursor`다.
- **정렬(기본값 7).** [목록(CT-01·02)](content-use-cases.md#목록-ct-0102)과 같은 규칙을 쓴다. `type=ALL`이면 방향과 관계없이 폴더 그룹을 먼저 반환한다. `NAME`은 비교 이름으로 정렬하고, `SIZE`에서 폴더 그룹은 `NAME`으로 정렬한다. `TRASHED_AT`은 루트의 `trashedAt`이다. 정렬 값이 같으면 PublicId에 같은 방향을 적용한다.
- **페이지.** `limit`은 기본 50, 1~100이며 [공통 cursor 계약](../../.llm/api/common-contract.md#7-cursor-pagination)을 따른다. 저장 계층이 정렬 그룹·정렬 값·PublicId로 위치 토큰을 만들고, API가 요청자·route와 `type`·`sort`·`direction`에 묶어 서명한다. 페이지마다 필터가 최신 권한을 다시 평가한다.
- **찾기(기본값 9).** 이름 조건과 휴지통 폴더의 하위 보기는 두지 않는다. 하위 항목은 상세(FD-02·FL-01)로 볼 수 있고, TR-03·TR-04의 대상으로 지정할 수 있다(기본값 3).
- 조회에는 트랜잭션과 잠금을 쓰지 않는다. 한 페이지의 `ancestors`는 검색처럼 `IFolderAncestryBatchReader`로 한 번에 읽는다.

## 작업 요청 (TR-02~04)

```json
{
  "operationType": "RESTORE",
  "target": {
    "type": "FOLDER",
    "publicId": "01977b63-0773-78cb-bc18-9bb4a1fc4001"
  },
  "restore": {
    "parentFolderPublicId": null,
    "name": "Old Documents (2)"
  }
}
```

### 공통 흐름

1. **입력.** `operationType`(`TRASH`·`RESTORE`·`PURGE`)과 `target`(`type`은 `FILE`·`FOLDER`, `publicId`)이 필요하다. `restore`는 RESTORE에만 쓰며, 다른 유형에 null이 아닌 `restore`를 보내면 400이다. 형식 검사는 트랜잭션 전에 한다. `Idempotency-Key`가 없거나 형식이 틀리면 400이다.
2. **잠금(기본값 2).** 트랜잭션 첫 단계에서 Mount 행을 잠근다. 폴더 대상은 세 유형 모두 배타 잠금(`FOR NO KEY UPDATE`), 파일 대상은 공유 잠금(`FOR SHARE`)이다. 잠근 행으로 Mount의 Space 소속과 `ACTIVE` 상태를 확인하고, 같은 트랜잭션에서 Space 상태도 다시 읽는다(`ContentUseCaseSupport.ConfirmActiveScopeAsync`). 보관 상태이면 409 `MOUNT_ARCHIVED`·`SPACE_ARCHIVED`다.
   - 폴더 대상 요청은 같은 Mount의 폴더 생성·이동, 업로드 예약·finalize, 다른 작업 요청과 직렬화된다. 그래서 조상·위치·깊이 확인이 그 사이의 트리 변경과 겹치지 않는다. 같은 트리의 작업 요청도 한 줄로 들어오므로, 처리 중인 트리 안에 새 작업이 생기지 않고 작업 사이의 앞뒤가 정해진다.
   - 파일에는 하위 항목이 없어 공유 잠금으로 충분하다. 파일 대상 요청끼리는 함께 들어갈 수 있지만, 서로 다른 파일은 서로의 조상·하위가 될 수 없다. 같은 파일이면 버전과 활성 작업 유일성 인덱스가 하나만 통과시킨다.
3. **대상 조회.** `target.type`에 따라 `IFolderReader`·`IFileReader`로 경로 Mount 안의 대상을 읽는다. 없으면 404다.
4. **같은 작업.** 같은 대상·같은 유형의 끝나지 않은 작업이 있으면 새로 만들지 않고 그 작업을 202로 반환한다. RESTORE의 목적지나 이름이 달라도 기존 작업을 반환한다. 이 응답도 멱등 완료 기록으로 남긴다.
5. **대상 상태.** `PURGING`·`PURGED` 대상은 상세와 같이 404다. 대상이 다른 작업의 중간 상태(`TRASHING`·`RESTORING`)이면 409 `TRASH_OPERATION_CONFLICT`이며, 그 작업이 끝난 뒤 다시 요청한다(기본값 2). 그 밖에 유형의 출발 상태가 아니면 409 `TRASH_INVALID_STATE`다. 출발 상태는 TRASH가 `ACTIVE`, RESTORE·PURGE가 `TRASHED`다.
6. **조상.** 대상의 조상 사슬을 읽는다(`IFolderAncestryReader`). 조상 중에 중간 상태가 있으면 409 `TRASH_OPERATION_CONFLICT`다(기본값 2). TRASH는 조상이 모두 `ACTIVE`여야 하며, 그 밖의 이유로 `ACTIVE`가 아닌 조상이 있으면 409 `TRASH_INVALID_STATE`다. RESTORE·PURGE의 대상은 `TRASHED` 조상 아래에 있어도 된다(기본값 3).
7. **하위.** 폴더 대상 아래에 끝나지 않은 작업이 있어도 요청을 막지 않는다. 그 작업들은 멈추지 않고, 이 작업이 그 작업들이 끝날 때까지 처리를 기다린다(기본값 2, [TR-06 2단계](#공통)). 그래서 요청에서는 하위를 확인하지 않는다.
8. **유형별 확인과 루트 전이.** 아래 절을 따른다.
9. **작업 등록.** `TrashOperation.Create`가 `PENDING` 작업과 `TrashOperationRequested`를 만든다. 작업을 등록하고 받은 내부 ID로 루트를 전이한다. 요청자가 행위자다. 작업 등록 시 수집한 이벤트, 멱등 완료 기록과 감사 기록(TRASH·PURGE만)을 함께 커밋한다(기본값 14).
10. **응답.** 202와 작업 리소스, `Location: O`를 반환한다. 새 작업의 `status`는 `PENDING`이고 `processedCount`는 0이다.
11. **저장 오류.** 대상의 버전 충돌(`PRECONDITION_FAILED`)과 활성 작업 유일성 위반은 겹친 요청이 있었다는 뜻이므로 409 `TRASH_OPERATION_CONFLICT`로 바꾼다. 다시 요청하면 4단계가 진행 중인 작업을 반환한다. RESTORE의 이름 유일성 위반(`CONTENT_NAME_CONFLICT`)은 409 `TRASH_RESTORE_NAME_CONFLICT`다.

- **멱등.** `Idempotency-Key`는 요청자·POST·`M/trash-operations` 경로에 묶고, 지문은 미디어 타입, `operationType`, `target`, `restore`(목적지의 생략·null·값을 구분)로 만든다. Mount 필터가 멱등 필터보다 먼저 실행되므로 재생에도 최신 `FILES_WRITE`가 필요하다. 같은 입력의 완료 요청은 최초 202 본문과 `Location`을 재생하므로 `status`는 최초 값이며, 최신 상태는 TR-05로 읽는다. 다른 입력은 409 `IDEMPOTENCY_KEY_REUSED`, 처리 중인 동일 요청은 409 `IDEMPOTENCY_REQUEST_IN_PROGRESS`다. [멱등 키 구현](../../src/CloudSharp.Api/README.md#idempotency-key)
- **용량.** 휴지통 파일도 영구 삭제 전까지 Space·Mount 사용량에 들어 있으므로, 세 요청 모두 용량을 확인하거나 바꾸지 않는다. 사용량은 TR-06의 PURGE가 줄인다.

### 휴지통으로 이동 (TR-02)

- 대상과 조상이 모두 `ACTIVE`이면 `BeginTrash(작업)`로 루트를 `TRASHING`으로 바꾼다. 이때부터 트리 아래의 생성·이동·이름 변경, 업로드 finalize, 태그 교체와 다운로드·미리보기·공유 접근이 조상 확인에서 막힌다. 이미 발급된 다운로드 grant도 다음 Range 요청부터 거부된다.
- `TRASHING` 루트는 Worker가 끝낼 때까지 이름을 점유하고, `TRASHED`가 되면 이름을 놓는다.
- 악성 탐지 여부와 대응 단계, 공유 링크, 대상 아래의 진행 중인 업로드는 요청을 막지 않는다. 그런 업로드는 finalize의 조상 확인에서 실패한다.
- 대상 아래에 따로 휴지통에 들어간 항목이 있어도 요청할 수 있다. 그 항목의 작업이 끝나지 않았으면 이 작업은 그 작업이 끝난 뒤에 처리된다(기본값 2). 그 항목은 자기 작업의 루트로 남는다(기본값 5).

### 복원 (TR-03)

`restore`를 생략하거나 null로 보내면 원래 위치에 현재 이름으로 복원한다.

1. **목적지.** `restore.parentFolderPublicId`를 생략하면 현재 부모(휴지통에 들어갈 때의 위치), null이면 Mount 최상위, PublicId면 같은 Mount의 해당 폴더다. API는 생략과 null을 구분해 바인딩한다. 목적지 폴더가 없거나, 파일이거나, `PURGING`·`PURGED`이면 404다. 목적지와 그 조상이 모두 `ACTIVE`가 아니면 409 `FOLDER_INVALID_STATUS`다. 원래 부모가 휴지통에 있을 때도 이 오류이며, 클라이언트는 다른 목적지를 지정한다.
2. **이름.** `restore.name`을 생략하면 현재 이름을 쓴다. null은 400이고, 값은 콘텐츠 이름 규칙으로 검사한다. 파일 대상의 새 이름에는 FL-02와 같은 파일명 안전 정책을 적용한다. [파일 확장자 정책](file-use-cases.md#변경-흐름과-트랜잭션)
3. **순환과 깊이.** 목적지가 대상 자신이거나 그 하위이면 409 `FOLDER_CYCLE`이다. 하위 항목은 `ACTIVE`가 아니므로 1단계에서 먼저 걸리지만 도메인 행위가 다시 막는다. 폴더 대상은 목적지 단계에 대상의 높이를 더한 값이 100을 넘으면 409 `FOLDER_DEPTH_EXCEEDED`다(`IFolderHeightReader`, 휴지통의 하위 폴더 포함). 휴지통의 하위 폴더도 깊이에 넣어 왔으므로, 원래 위치와 Mount 최상위로의 복원은 깊이 때문에 실패하지 않는다. [깊이 규칙](folder-use-cases.md#공통-규칙)
4. **이름 충돌.** 목적지에 비교 이름이 같은 `ACTIVE`·`TRASHING`·`RESTORING` 항목이나 만료 전 `ACTIVE` 업로드 예약이 있으면 409 `TRASH_RESTORE_NAME_CONFLICT`다. 이름이나 위치를 자동으로 바꾸지 않으며, 클라이언트는 `restore.name`이나 다른 목적지로 다시 요청한다. 예약 확인은 Upload 구현과 함께 연결한다.
5. **루트 전이(기본값 4).** `BeginRestore(목적지, 이름)`로 루트를 바로 목적지와 이름으로 옮기고 `RESTORING`으로 바꾼다. 루트의 작업 참조(TRASH 작업)와 `trashedAt`은 복원이 끝날 때까지 둔다. 이때부터 루트가 목적지에서 이름을 점유하고, 트리 아래의 쓰기와 접근은 계속 막힌다. 그래서 Worker 단계에는 실패할 업무 조건이 없다.
6. **복원 범위(기본값 5).** 루트와 같은 TRASH 작업으로 휴지통에 들어간 하위 항목만 복원한다. 루트보다 먼저 따로 휴지통에 들어간 하위 항목은 휴지통에 남고 따로 복원한다.

복원하면 태그 연결, 검사 판정, 공유 링크가 그대로 돌아온다. 휴지통에 있는 동안 기록된 검사 판정과 자동 태그도 남는다.

### 영구 삭제 (TR-04)

- 대상이 `TRASHED`이면 `BeginPurge(작업)`로 루트를 `PURGING`으로 바꾼다. 이때부터 대상은 상세·목록에서 404이며 되돌릴 수 없다.
- 범위는 루트 아래의 `PURGED`가 아닌 모든 항목이다. 루트보다 먼저 따로 휴지통에 들어간 하위 항목도 함께 영구 삭제한다(기본값 6).
- `ACTIVE` 항목은 바로 영구 삭제할 수 없다. TRASH가 끝난 뒤 PURGE를 요청한다.

## 작업 조회 (TR-05)

- **응답.** `operationPublicId`, `operationType`, `status`, `target`(`type`·`publicId`), `processedCount`, `lastErrorCode`, `createdAt`, `updatedAt`이다. TR-02~04의 202 응답도 같은 형식이다. 작업은 사용자가 바꾸는 리소스가 아니므로 ETag를 주지 않는다.
  - `processedCount`는 작업이 목표 상태로 바꾼 항목 수이며 루트를 포함한다. 전체 수는 주지 않으며 `trash_operations.total_count`도 채우지 않는다(기본값 10).
  - `lastErrorCode`는 마지막으로 실패한 시도의 원인이다. 재시도해 `COMPLETED`가 되면 null로 지운다. `TRASH_RETRY_EXHAUSTED`이면 더 이상 재시도하지 않는다(기본값 10).
  - `updatedAt`은 상태나 진행이 마지막으로 바뀐 시각이다(기본값 10).
  - 앞선 작업을 기다리는 동안에는 `PENDING`이고 `processedCount`는 0이다(기본값 2).
- **인가.** 같은 Space에서 작업을 찾지 못하거나, 요청자가 아니면서 `OPERATIONS_MANAGE`도 없으면 404다. 다른 Space의 작업 PublicId도 404다. 보존 Worker가 만든 작업은 요청자가 없으므로 `OPERATIONS_MANAGE`로만 볼 수 있다(기본값 11).
- Mount 권한은 다시 보지 않는다. 요청자는 이미 대상 PublicId를 알고 있고, `OPERATIONS_MANAGE`를 가진 기본 OWNER·ADMIN은 Mount 덮어쓰기를 우회하기 때문이다. 정지된 Membership은 Space 기본 접근 자격이 없으므로 본인 작업도 404다.
- **작업 목록 없음(기본값 18).** 작업 목록 API는 두지 않는다. 클라이언트는 202 응답의 작업 PublicId로 조회하고, ID를 잃으면 대상의 `lifecycleStatus`(`TRASHING`·`RESTORING`)로 진행 중임을 본다. Upload도 ID로만 조회한다.
- 조회에는 트랜잭션과 잠금을 쓰지 않는다.

## 작업 처리 (TR-06)

### 공통

1. **전달.** `trash` 그룹은 공용 Stream의 `TrashOperationRequested`를 읽고 작업 PublicId로 TR-06을 실행한다. 같은 이벤트의 중복은 그룹별 실행 이력으로 걸러낸다. 다른 이벤트가 같은 작업을 가리켜도 3단계의 점유 조건을 지킨다. [Outbox와 Worker 설계](../adr/outbox-worker.md)
2. **앞선 작업 대기(기본값 2).** `PENDING` 작업을 가져가기 전에, 이 작업보다 먼저 만들어졌고 끝나지 않은 작업 중 루트가 이 작업의 루트 아래에 있는 것이 있는지 같은 트랜잭션에서 확인한다. 있으면 가져가지 않고 `PENDING`으로 둔다. 대기는 실패가 아니므로 시도 수도 오르지 않는다.
   - 루트가 중간 상태인 동안 그 아래에는 새 작업이 생기지 않으므로 기다릴 대상은 늘지 않는다. 먼저 만든 작업만 기다리므로 서로 기다리는 일도 없다.
   - 앞선 작업의 `Complete`에서 완료 이벤트가 생긴다. 같은 트랜잭션에서 RP-71로 대기 작업을 ID 순으로 잠그고 각 작업의 [전달 상태](../policies/worker-job-policies.md#업무-복구)를 다시 확인한다. `None`·`Succeeded`일 때만 공통 수집기에 `TrashOperationRequested`를 추가한다. 조회 실패 시 완료도 롤백한다. 놓친 전달은 TR-08이 보완한다.
   - 앞선 작업이 재시도를 소진해 멈추면 이 작업도 계속 기다린다. 관리자가 원인을 고친 뒤 TR-11로 앞선 작업을 다시 시작해 끝내면 이어서 처리된다.
3. **claim.** 트랜잭션에서 `PENDING` 작업이나 lease가 끝난 `PROCESSING` 작업을 `Start(workerId, leaseExpiresAt)`로 가져간다. `workerId`는 [실행 이력의 점유 회차](../adr/consumer-group-execution.md#도메인-점유와의-관계)를 포함한 `{JobId:N}:{attempt}`다. 같은 인스턴스가 인계해도 점유자가 달라진다. 점유에 성공하면 휴지통 작업의 시도 수가 1 오른다. 해당 작업의 기존 점유가 유효하거나 작업이 이미 끝났으면 아무것도 바꾸지 않는다. lease가 끝난 작업은 이미 2단계를 지났으므로 다시 확인하지 않는다.
4. **루트 확인.** 루트가 작업 유형의 중간 상태이고 작업 참조가 맞는지 확인한다. TRASH·PURGE는 루트가 이 작업을, RESTORE는 루트가 TRASH 작업을 가리켜야 한다. 맞지 않으면 `TRASH_INVALID_STATE`로 실패한다.
5. **batch.** 하위 항목을 batch로 읽어 도메인 행위로 바꾸고, 같은 트랜잭션에서 작업의 cursor·`processedCount`·lease를 갱신한다.
   - 작업 행은 lease 소유자와 상태를 조건으로 갱신한다. lease를 잃었으면 batch를 롤백하고 멈추며, 다른 Worker가 같은 작업을 이어서 처리한다.
   - 항목은 관찰한 버전으로 저장한다. 검사 판정(FL-04)·자동 태그(TG-08)·격리 해제(FL-07)처럼 휴지통 파일에도 허용된 쓰기와 버전이 충돌하면 그 batch만 다시 읽어 처리한다.
   - 이미 목표 상태인 항목은 건너뛴다. 처리 대상이 상태와 작업 참조로 정해지므로, cursor를 잃거나 Worker가 중간에 멈춰도 다시 읽으면 같은 결과가 된다. 그래서 [RP-72](../repositories/trash-repositories.md#남은-항목)는 cursor를 쓰지 않고 batch마다 남은 항목을 다시 찾는다(제안).
   - batch와 조회는 Mount 행을 잠그지 않는다. 루트의 중간 상태가 하위의 사용자 쓰기와 새 작업을 막고, 2단계의 대기가 앞선 작업과 겹치지 않게 한다(기본값 2). 조상 폴더의 이름 변경·이동은 허용되며, 트리가 함께 움직이므로 처리에 영향이 없다.
6. **완료.** 하위 처리가 끝나면 한 트랜잭션에서 루트를 최종 상태로 바꾸고, 작업을 `Complete`하고, 완료 이벤트를 기록한다. 루트를 마지막에 바꿔야 처리하는 동안 트리가 막힌다.
7. **실패.** 휴지통 작업의 실패는 별도 트랜잭션에서 `Fail(오류 코드)`로 기록하고 TR-08이 재시도한다. 실패를 기록하면 유즈케이스는 성공으로 끝나므로 Worker가 ACK한다. 결과에 작업 상태와 이번 처리의 원래 원인을 담는다. 시도 수가 최대 시도 수(Worker 설정)에 이른 처리가 실패하면 `TRASH_RETRY_EXHAUSTED`를 남기고, Worker 호스트가 결과의 원래 원인을 Error 수준의 구조화 로그와 지표로 남겨 경보에 걸리게 한다(기본값 17). 루트는 중간 상태에 남아 트리를 계속 막으며, 관리자가 원인을 고친 뒤 TR-11로 다시 시작한다.
8. **Space·Mount 상태.** 접수된 작업은 그 뒤 Space·Mount가 보관되어도 끝까지 처리한다(기본값 12). Space 삭제 흐름과의 순서는 [Space 삭제 완료](../decisions/follow-up-use-cases.md#유즈케이스)를 설계할 때 정하며, 그때까지는 Space 상태와 관계없이 처리한다.

### TRASH

- **대상.** 루트에서 시작해, `ACTIVE` 폴더와 이 작업이 이미 휴지통에 넣은 폴더를 따라 내려가며 만나는 `ACTIVE` 항목이다. 그 밖의 상태(따로 휴지통에 들어간 항목과 그 하위, `PURGED`)로는 내려가지 않는다.
- **항목.** 같은 트랜잭션에서 `BeginTrash(작업)`와 `MarkTrashed(now)`를 차례로 호출해 `TRASHED`로 바꾼다. 이름을 놓는다.
- **완료.** 루트를 `MarkTrashed`로 `TRASHED`로 바꾸고 `trashedAt`을 기록한다. `TreeTrashed`를 기록한다.
- 태그 연결, 검사 판정, 공유 링크, 사용량은 바꾸지 않는다.

### RESTORE

- **대상.** 루트가 가리키는 TRASH 작업과 같은 작업을 가리키는 `TRASHED` 하위 항목이다. 그런 폴더와 이 작업이 이미 복원한 폴더를 따라 내려간다. 다른 작업을 가리키는 항목과 `PURGING`·`PURGED` 항목으로는 내려가지 않는다(기본값 5).
- **항목.** 위치와 이름을 그대로 둔 채 `Restore`로 `ACTIVE`로 바꾸고, 작업 참조와 `trashedAt`을 지운다. 같은 TRASH 작업의 항목은 휴지통에 들어갈 때 이름이 겹치지 않았고, 그 뒤 부모가 `ACTIVE`가 아니어서 새 항목이 생길 수 없었으므로 이름이 충돌하지 않는다.
- **완료.** 루트를 `MarkRestored`로 `ACTIVE`로 바꾸고 작업 참조와 `trashedAt`을 지운다. `TreeRestored`를 기록한다.

### PURGE

1. **전이.** 루트 아래의 `TRASHED` 하위 항목을 batch로 `BeginPurge(작업)`해 `PURGING`으로 바꾼다. 저장소를 지우기 전에 바꿔야 그 항목이 복원 대상이 되지 않는다.
2. **저장소 삭제.** `PURGING` 파일마다 저장소 객체와 썸네일 같은 파생 자산을 트랜잭션 밖에서 지운다. 이미 없는 객체는 성공으로 본다.
3. **확정.** 지운 파일을 batch 트랜잭션에서 `MarkPurged`로 `PURGED`로 바꾸고 `purgedAt`을 기록한다. 같은 트랜잭션에서 크기 합계만큼 `Space.ReleaseUsedStorage`로 사용량을 줄이고(합계가 0이면 호출하지 않는다), 대상이 그 항목인 공유 링크를 폐기한다([Share SH-13](share-link-use-cases.md#대상-영구-삭제에-따른-폐기-sh-13)). 폴더는 그 아래 항목이 모두 `PURGED`가 된 뒤 `PURGED`로 바꾼다.
4. **완료.** 루트를 `PURGED`로 바꾸고 `TreePurged`를 기록한다. 파일 루트는 2·3단계를 루트에 적용한다.

- **삭제 실패.** 저장소 삭제가 실패하면 그 파일은 `PURGING`에 남고, 작업은 `TRASH_STORAGE_DELETE_FAILED`로 실패해 재시도 대상이 된다. 사용량은 `PURGED`가 될 때까지 그 파일을 포함한다. DB 상태와 저장소 삭제 결과는 reconciliation이 대조한다.
- **다른 흐름.** FL-04·TG-08은 `PURGING`·`PURGED` 파일을 바꾸지 않고 분석만 끝낸다. 발급된 다운로드 grant는 다음 Range 요청부터 404다. 태그 연결과 분석 행은 TR-09가 지운다.

## 보존 기간 만료 영구 삭제 (TR-07)

- 주기 Worker가 `purgeEligibleAt`이 지난 휴지통 루트를 오래된 순서로 batch로 읽는다. Space가 `DELETING`·`DELETED`이면 Space 삭제 흐름이 정리하므로 제외한다. 보관된 Space·Mount의 루트는 포함한다(기본값 12).
- 루트마다 한 트랜잭션에서 TR-04와 같은 순서로 PURGE 작업을 만든다. 다른 점은 사용자 권한과 멱등 키가 없고, 작업의 요청자가 없으며(기본값 11), Space·Mount가 보관 상태여도 만든다는 것이다.
- 진행 중인 PURGE가 이미 있으면 그대로 둔다. 상태가 바뀌었거나 `TRASH_OPERATION_CONFLICT`이면 건너뛰고 다음 주기에 다시 본다.
- 영구 삭제 감사의 행위자는 시스템이다.

## 작업 재시도·복구 (TR-08)

TR-08은 작업 행을 잠그고 현재 작업과 `trash` 그룹의 [전달 상태](../adr/consumer-group-execution.md#7-업무-복구의-전달-상태-조회)를 다시 확인한다. `None` 또는 `Succeeded`일 때만 아래 업무 규칙에 따라 재시도·재전달할 수 있다. 미발행·처리 중·격리 건은 건너뛴다. `Suspected`이면 v1에서는 원본을 보존하고 경보만 보낸다. 다른 그룹의 실패는 휴지통을 막지 않는다. [Worker의 처리 실패와 업무 재시도](../adr/outbox-worker.md#업무-재시도와의-경계)

- **업무 재시도.** TR-06이 저장한 `FAILED` 작업 중 시도 수가 최대보다 작고 대기 시간이 지난 작업을 `Retry`로 `PENDING`으로 되돌린다. `Retry`가 새 EventId로 `TrashOperationRequested`를 남긴다. 상태 갱신에 성공한 경우에만 이를 수집한다. 작업 PublicId는 유지한다. 대기 시간은 지수 backoff와 jitter를 적용하며 최대 시도 수와 간격은 Worker 설정이다.
- **lease 만료.** `PROCESSING` 작업의 점유가 만료되고 기존 전달로 이어서 처리할 수 없으면 전달 이벤트를 다시 등록한다. TR-06의 claim이 이어서 가져간다.
- **전달 누락.** 오래된 `PENDING` 작업에서 위 조건을 충족하고 기존 전달로 진행할 수 없을 때만 공통 수집기에 새 요청을 등록한다. 앞선 작업을 기다리는 경우 TR-06의 대기 확인에서 그대로 `PENDING`으로 남는다.
- **소진.** `TRASH_RETRY_EXHAUSTED` 작업은 다시 시도하지 않는다. 루트는 중간 상태에 남고, 관리자가 TR-10으로 찾아 원인을 고친 뒤 TR-11로 다시 시작한다. 기획서의 정합성 검사도 "완료되지 않은 purge 요청"으로 찾는다. [기획서 13.3](../../.llm/%EB%B0%B1%EC%97%94%EB%93%9C%20%ED%94%84%EB%A1%9C%EB%8D%95%EC%85%98%20%EC%8B%A0%EA%B7%9C%20%EA%B5%AC%EC%B6%95%20%EA%B8%B0%ED%9A%8D%EC%84%9C.md#133-정합성-검사)

## 영구 삭제 항목 정리 (TR-09)

- `PURGED` 항목의 메타데이터는 `purgedAt`에서 30일 뒤 hard delete한다. 순서는 [콘텐츠 테이블의 삭제 순서](../../.llm/database/content.md#관계-생성삭제-순서)를 따른다. 태그 연결·분석 행과 최신 분석 참조, 그 항목을 대상으로 한 공유 링크 행을 먼저 정리하고, 하위 항목을 상위보다 먼저 지운다. 이 30일과 아래의 14일은 휴지통 보존 기간과 같은 배포 설정 묶음에 두며, 적은 값이 기본값이다(기본값 16).
- 작업 행은 `COMPLETED`이고 끝난 지 14일이 지났으며, 참조하는 항목이 없거나 `PURGED` 항목만 참조할 때 지운다. `PURGED` 항목의 참조는 null로 바꾼 뒤 지운다(기본값 15).
  - `TRASHED`·`RESTORING` 항목이 참조하는 작업은 지우지 않는다. 휴지통 루트 판별과 복원 범위가 이 참조를 쓴다.
  - `FAILED` 작업은 루트가 중간 상태에 남아 있으므로 지우지 않는다. 지우면 그 트리를 품은 뒤 작업이 기다리지 않고 처리를 시작한다.
- 같은 실행에서는 작업 행을 먼저 정리하고 메타데이터를 지운다. 항목을 대상으로 한 작업 행이 남아 있으면 RESTRICT 외래 키 때문에 그 항목을 지울 수 없다.
- 대상이 영구 삭제된 공유 링크 행은 같은 실행에서 메타데이터보다 먼저 지운다(`IShareLinkCleaner`). 링크 행이 파일·폴더 행을 RESTRICT로 참조하기 때문이며, 끝난 링크의 일반 보존 기간(90일)을 기다리지 않는다. 이력은 AuditEvent에 남는다. [Share Link 기본값 17](share-link-use-cases.md#공유-기본값) · [전송·공유 테이블](../../.llm/database/transfer-sharing.md#트랜잭션과-삭제)

## 관리자 조회와 재시작 (TR-10·11)

재시도를 다 쓴 작업은 루트가 중간 상태에 남아 그 트리를 막고, 그 트리를 품은 뒤 작업도 기다리게 한다. 원인은 주로 저장소 삭제가 계속 실패하거나 데이터가 어긋난 경우이므로, 시스템 관리자가 원인을 고친 뒤 다시 시작한다(기본값 17). [관리자 API](../../.llm/api/admin-internal.md#31-실패한-휴지통-작업)

- **TR-10 목록.** Space 구분 없이 `FAILED` 작업을 마지막 변경 시각 내림차순, PublicId 순으로 정렬한 cursor 페이지다. 재시도를 기다리는 작업과 소진된 작업을 함께 담으며 `lastErrorCode`로 구분한다. 항목은 `operationPublicId`, `spacePublicId`, `mountPublicId`, `operationType`, `target`(`type`·`publicId`), `attempt`, `lastErrorCode`, `createdAt`, `updatedAt`이다. `limit`은 기본 50, 1~100이다.
- **TR-11 재시작.** `reason`이 필요하다. 트랜잭션에서 작업을 읽어 없으면 404, `FAILED`가 아니면 409 `TRASH_INVALID_STATE`다. 작업에는 ETag가 없으므로 `If-Match` 대신 상태로 경합을 막으며, 같은 재시작을 다시 보내면 409다. `Restart`가 시도 수를 0으로 되돌려 `PENDING`으로 바꾸고 전달 이벤트를 남긴다. 같은 트랜잭션에서 이벤트와 사유를 담은 AuditEvent를 함께 저장한다. 응답은 200과 TR-05 형식의 작업이다.
  - 다시 처리할 때도 TR-06의 앞선 작업 대기와 claim을 그대로 거친다. `lastErrorCode`는 작업이 끝날 때까지 남는다.
  - Space·Mount의 상태는 보지 않는다. 접수된 작업처럼 보관 상태와 관계없이 다시 처리한다(기본값 12).
- **경보.** 작업이 재시도를 다 쓰면 TR-06이 Error 로그와 지표를 남기고, 경보 규칙이 이를 잡는다.
- **두지 않는 것.** 작업을 되돌리거나 포기하는 기능은 두지 않는다. 진행 중인 작업을 멈추지 않고 취소를 두지 않는 것과 같은 이유다(기본값 2·13).

## 동시성

- **요청끼리.** 폴더 대상 요청은 Mount 배타 잠금으로 서로, 그리고 같은 Mount의 폴더 이동·생성·업로드와 직렬화된다. 파일 대상 요청은 공유 잠금이므로 폴더 대상 요청과는 직렬화되고 파일 대상 요청끼리는 함께 들어간다. 같은 파일에 대한 동시 요청은 버전과 활성 작업 유일성 인덱스가 하나만 통과시키며, 나머지는 409 `TRASH_OPERATION_CONFLICT`다.
- **요청과 Worker.** 처리 중인 루트 아래에서는 새 작업을 만들 수 없고, 사용자 쓰기도 조상 확인에서 막힌다. 루트 아래에 앞선 작업이 있으면 그 작업이 끝난 뒤에 처리를 시작한다(기본값 2). 그래서 동시에 처리되는 작업의 트리는 겹치지 않고 Worker는 Mount를 잠그지 않는다. 조상 폴더의 이동은 허용되며, 이동의 깊이 확인은 휴지통의 하위와 복원 중인 하위의 높이를 센다.
- **앞선 작업 대기.** 폴더 R을 복원하는 중에 상위 폴더 P를 휴지통으로 보내면, P는 바로 `TRASHING`이 되어 그 아래 쓰기가 막히고 P의 처리는 R의 복원이 끝난 뒤 시작한다. 복원된 R도 P와 함께 휴지통에 들어가므로 나중에 P를 복원하면 R도 돌아온다. 파일을 휴지통으로 보낸 직후 그 폴더를 보내는 경우도 409 없이 같은 방식으로 처리된다.
- **복원 경합.** RESTORE 요청은 목적지 이름을 바로 점유하므로, 처리하는 동안 같은 이름을 만들거나 옮겨 올 수 없다. 서로 다른 루트를 같은 위치에 같은 이름으로 동시에 복원하면 이름 유일성 인덱스가 하나만 통과시킨다.
- **보존 Worker와 사용자.** 같은 루트에 대한 TR-07과 TR-03·TR-04는 Mount 잠금으로 직렬화된다. 사용자가 먼저 복원하면 TR-07은 상태가 바뀐 루트를 건너뛰고, TR-07이 먼저 PURGE를 만들면 사용자의 복원은 404다.
- **Mount·Space 보관.** 보관과 요청은 잠금으로 직렬화되므로 보관 뒤에 커밋되는 요청이 없다. 이미 접수된 작업은 계속 처리한다(기본값 12).

## 오류 계약

| 상황 | API 결과 |
|---|---|
| 잘못된 UUID·필드, 허용하지 않는 `operationType`·`target.type`, RESTORE가 아닌 작업의 `restore`, `restore.name: null`, 이름 규칙 위반, 허용하지 않는 `type`·`sort`·`direction`, 범위 밖 `limit`, 없거나 잘못된 `Idempotency-Key` | 400 `REQUEST_VALIDATION_FAILED`(이름 오류는 `restore.name`/`CONTENT_NAME_INVALID`) |
| 위조됐거나 조회 조건과 맞지 않는 cursor | 400 `CURSOR_INVALID` |
| Session 인증 실패 | 401 공통 인증 오류 |
| Space·Mount·대상·목적지·작업 미존재, 다른 Mount·Space의 대상·목적지·작업, `target.type`과 종류가 다른 대상, 목적지 자리의 파일, `PURGING`·`PURGED` 대상·목적지, `MOUNT_VIEW`·`FILES_READ`·`FILES_WRITE` 부족, 요청자도 아니고 `OPERATIONS_MANAGE`도 없는 작업 조회, `DELETING`·`DELETED` Space | 404 `RESOURCE_NOT_FOUND` |
| 대상이 유형의 출발 상태가 아님, TRASH 대상의 조상이 `ACTIVE`가 아님(중간 상태 제외) | 409 `TRASH_INVALID_STATE` |
| 대상이나 조상이 중간 상태(같은 대상·같은 유형의 작업은 제외), 저장 시 겹친 요청 | 409 `TRASH_OPERATION_CONFLICT` |
| 복원 목적지나 그 조상이 `ACTIVE`가 아님(원래 부모가 휴지통에 있음 포함) | 409 `FOLDER_INVALID_STATUS` |
| 복원 목적지가 대상 자신이나 그 하위 | 409 `FOLDER_CYCLE` |
| 복원하면 폴더가 100단계를 넘음 | 409 `FOLDER_DEPTH_EXCEEDED` |
| 복원 위치에 비교 이름이 같은 항목이나 업로드 예약이 있음 | 409 `TRASH_RESTORE_NAME_CONFLICT` |
| 보관된 Space·Mount에 작업 요청 | 409 `SPACE_ARCHIVED`·`MOUNT_ARCHIVED` |
| 멱등 키를 다른 입력에 재사용했거나 동일 요청이 처리 중 | 409 `IDEMPOTENCY_KEY_REUSED`·`IDEMPOTENCY_REQUEST_IN_PROGRESS` |
| PostgreSQL 가용성 장애 | 503 `DEPENDENCY_UNAVAILABLE` |

미존재와 권한 부족은 code까지 같은 404이므로 `TRASH_TARGET_NOT_FOUND`는 응답에 쓰지 않는다. 필터의 확인 순서와 도메인 불변 조건 위반(`CONTENT_INVALID_STATE`)의 409 `REQUEST_CONFLICT` 변환은 [Folder 오류 계약](folder-use-cases.md#오류-계약)과 같다. 작업 생성은 `If-Match`를 받지 않으므로 412·428이 없다. 관리자 유즈케이스(TR-10·11)는 관리자 공통 정책을 따른다. `SYSTEM_ADMIN`이 아니면 403, `reason`이 없으면 400 `ADMIN_REASON_REQUIRED`, 작업이 없으면 404, `FAILED`가 아니면 409 `TRASH_INVALID_STATE`다.

작업의 `lastErrorCode`는 다음 중 하나다. 복원 위치의 이름 충돌과 깊이 초과는 요청에서 409로 끝나므로 작업 오류로 남지 않는다(기본값 4).

| 코드 | 원인 | 다음 처리 |
|---|---|---|
| `TRASH_STORAGE_DELETE_FAILED` | PURGE의 저장소 객체·파생 자산 삭제 실패 | 재시도 |
| `TRASH_INVALID_STATE` | 루트나 하위 항목이 작업과 맞지 않는 상태 | 재시도 |
| `DEPENDENCY_UNAVAILABLE` | PostgreSQL·저장소 가용성 장애 | 재시도 |
| `TRASH_RETRY_EXHAUSTED` | 최대 시도 수 소진 | 멈춤. 관리자가 TR-11로 다시 시작 |

## 다른 유즈케이스와의 경계

- **Folder·File·Content.** 휴지통 상태 항목의 상세·목록·검색 표시와 쓰기·접근 거부는 각 문서의 수명 주기 표를 따르며, 세 문서의 표에는 `RESTORING`을 `TRASHING`과 같은 행으로 더했다(기본값 4). TR-03은 Folder의 위치 확인·순환 검사·깊이·이름 충돌 규칙을 그대로 쓰며, 이름 충돌 코드만 `TRASH_RESTORE_NAME_CONFLICT`다. [Folder의 휴지통 경계](folder-use-cases.md#휴지통업로드와의-경계) · [File의 휴지통 경계](file-use-cases.md#생성휴지통전송과의-경계)
- **Upload.** 생성과 finalize는 대상 폴더와 조상이 `ACTIVE`인지 확인하므로 휴지통 트리 아래에 파일이 생기지 않는다. 이름 예약 확인은 `RESTORING` 항목도 점유로 본다(기본값 4). 반대로 진행 중인 업로드의 예약은 TR-03의 이름 충돌 대상이다. [업로드 파이프라인](../../.llm/pipeline/upload.md)
- **다운로드·미리보기·공유.** FL-03이 대상과 조상의 `ACTIVE`를 확인하므로 TRASH 요청 직후부터 원문 접근이 막힌다. 공유 링크는 휴지통에 있는 동안 남아 있다가 복원하면 다시 동작하고, PURGE가 폐기한다. [접근 판정](file-use-cases.md#접근-판정-fl-03) · [Share Link 유즈케이스](share-link-use-cases.md#다른-유즈케이스와의-경계)
- **Tag·FileAnalysis.** TG-07은 휴지통의 파일을 바꾸지 않는다. FL-04 검사 판정과 TG-08 자동 태그는 `PURGING`·`PURGED`가 아닌 휴지통 파일에도 기록되어 복원 뒤에도 남는다. 버전이 충돌하면 TR-06 batch가 다시 읽는다.
- **Space·Mount 사용량.** Space 사용량은 PURGE가 파일을 `PURGED`로 확정할 때만 줄고, Mount 사용량(MT-11)은 `PURGED`가 아닌 파일을 센다. 휴지통 파일은 영구 삭제 전까지 quota를 차지한다.
- **Space 삭제.** `DELETING`·`DELETED` Space는 사용자 경로에서 404이고 TR-07이 제외한다. 소속 콘텐츠는 Space 삭제 흐름이 정리한다.
- **Mount 보관.** 보관은 TR-02~04만 막는다. TR-01 조회, 접수된 작업의 처리, TR-07은 계속된다(기본값 12).
- **감사.** 휴지통 이동과 영구 삭제 요청(TR-07 포함), 관리자 재시작(TR-11)을 AuditEvent로 남긴다. 복원 요청과 영구 삭제 완료는 남기지 않으며, 완료 시각은 작업 기록과 로그로 확인한다(기본값 14). 기록에는 행위자, Space·Mount, 작업 유형과 작업 PublicId, 대상 유형과 PublicId, 결과를 담는다. [AuditEvent 도메인](../../.llm/domains/audit-event.md)
- **알림과 화면 갱신.** `TreePurged`와 `TRASH_RETRY_EXHAUSTED`로 확정된 `TrashOperationFailed`만 요청자에게 알린다. 요청자가 없으면 알림을 생략한다. 세 종류의 완료는 목록과 휴지통을 함께, 실패는 휴지통을 갱신한다. [소비자 그룹](../events/consumer-groups.md)

## Core 구현 계약

| 유즈케이스 | 입력 | 결과 |
|---|---|---|
| `ListTrashUseCase` (TR-01) | `ListTrashQuery(Mount, Cursor, Limit, Type, Sort, Descending)` | `TrashPageDto(Items, NextCursor)` |
| `RequestTrashUseCase` (TR-02) | `RequestTrashCommand(Mount, Target)` | `TrashOperationDto` |
| `RequestRestoreUseCase` (TR-03) | `RequestRestoreCommand(Mount, Target, RestoreParentChange?, Name?)` | `TrashOperationDto` |
| `RequestPurgeUseCase` (TR-04) | `RequestPurgeCommand(Mount, Target)` | `TrashOperationDto` |
| `GetTrashOperationUseCase` (TR-05) | `GetTrashOperationQuery(Space, OperationPublicId)` | `TrashOperationDto` |
| `ListFailedTrashOperationsUseCase` (TR-10) | `ListFailedTrashOperationsQuery(Admin, Cursor, Limit)` | `AdminTrashOperationPageDto(Items, NextCursor)` |
| `RetryTrashOperationUseCase` (TR-11) | `RetryTrashOperationCommand(Admin, OperationPublicId, Reason)` | `TrashOperationDto` |

- `Mount`는 `AuthorizedMountContext`, `Space`는 `AuthorizedSpaceContext`다. `Target`은 `TrashTarget(Type, PublicId)`다. `RestoreParentChange`는 `FolderParentChange`와 의미가 같다. 생략하면 현재 부모이고, `Value`가 null이면 Mount 최상위다. `Name`을 생략하면 현재 이름이다.
- `TrashOperationDto`는 TR-05 응답 필드를, `TrashItemDto`는 TR-01 항목 필드를 담는다. `Ancestors`는 Folder 상세와 같은 `ContentAncestorDto` 목록이다. API는 `operationType` 값에 따라 세 요청 유즈케이스 중 하나를 부른다.
- TR-01~05와 TR-10·11은 `UseCases/Trash` 아래에 두고 `AddTrashServices`에서 `AddLoggedUseCase`로 등록한다. `Admin`은 File 유즈케이스에서 정한 관리자 context다. TR-06~09는 Worker 호스트의 handler가 부르는 유즈케이스로 두고 API DI에 등록하지 않는다. `.llm`의 `ITrashUseCases` 묶음 인터페이스 대신 유즈케이스별 `IUseCase<TInput, TOutput>` 계약을 따른다.
- `TrashOperation` 도메인은 `.llm` 설계의 `Start`·`Advance`·`Complete`·`Fail`·`Retry`를 둔다. `Start`는 `PENDING`이나 lease가 끝난 `PROCESSING`에서만 허용하고 시도 수를 올린다. `Advance`는 `PROCESSING`에서 cursor와 처리 수를 갱신하며 처리 수는 줄지 않는다. `Complete`는 `lastErrorCode`를 지운다(기본값 10).
- TR-06은 lease 길이와 최대 시도 수를 `TrashProcessingSettings`로 받고, 결과로 작업 상태, `lastErrorCode`, 이번 처리의 실패 원인을 돌려준다.

포트 이름은 구현할 때 조정할 수 있지만 책임은 다음과 같이 나눈다. 잠금과 쓰기 포트를 트랜잭션 밖에서 호출하면 programmer error로 처리한다.

| 포트 | 책임 |
|---|---|
| `ITrashOperationReader` | Space 내부 ID와 PublicId로 작업 snapshot을 읽는다(TR-05). 대상·유형의 끝나지 않은 작업을 찾는다. 지정 작업보다 먼저 만들어진 끝나지 않은 작업 중 루트가 지정 폴더 아래에 있는 작업이 있는지 반환하고(TR-06 대기), 끝난 작업의 루트를 품고 기다리는 작업을 찾는다. 끝나지 않은 작업마다 루트의 조상 사슬을 보므로 트리 크기가 아니라 작업 수에 비례한다. 관리자 목록을 위해 Space 구분 없이 `FAILED` 작업 페이지를 읽는다(TR-10). |
| `ITrashOperationWriter` | 추가·변경할 `TrashOperation`을 받고 비교용으로만 `TrashOperationSnapshot`을 사용한다. 추가 시 내부 ID를 반환한다. 상태·cursor·처리 수·lease 변경은 관찰한 상태와 점유 조건이 맞아야 한다. 수락한 변경만 이벤트를 수집한다. |
| `IEventCollector` | 선행 작업 완료 후 대기 해제와 TR-08의 상태 변경 없는 재전달에만 사용한다. [이벤트 수집과 적재](../adr/outbox-worker.md#이벤트-수집과-적재) |
| `ITrashListReader` | Mount의 휴지통 루트를 `trash_operations` 기준으로 유형·정렬·cursor에 따라 한 페이지 읽는다. |
| `ITrashTreeReader` | 작업 유형별 규칙으로 다음 batch의 하위 항목을 `File`·`Folder` snapshot과 버전으로 읽고 다음 cursor를 돌려준다. |
| `ITrashRetentionReader` | 보존 기간이 지난 휴지통 루트를 오래된 순서로 batch로 읽는다. `DELETING`·`DELETED` Space는 뺀다. |
| `ITrashMaintenanceReader` | 재시도할 `FAILED` 작업, lease가 끝난 작업, 오래 `PENDING`인 작업을 읽는다. |
| `IPurgedContentCleaner` | TR-09의 hard delete를 FK 순서대로 집합 단위로 처리한다. 작업 행 정리와 공유 링크 행 정리(`IShareLinkCleaner`)를 메타데이터 정리보다 먼저 호출한다. |
| 저장소 삭제 포트 | 저장소 객체와 파생 자산을 지운다. 없는 객체는 성공이다. 기획서 storage port의 "객체 삭제"다. |
| `IShareLinkRevoker` | 대상이 지정 항목인 `ACTIVE`·`DISABLED` 공유 링크의 폐기를 등록한다(Share SH-13). 실제로 폐기한 링크별로 `ShareLinkRevoked`를 수집한다. |
| `TrashRetentionPolicy` | 배포 설정의 보존 기간을 받아 `purgeEligibleAt`과 TR-07·TR-09의 기준 시각을 계산한다(`Policies/Retention`). |

`ContentUseCaseSupport.ConfirmActiveScopeAsync`(`IContentTreeLock`·`ISpaceAuthorizationReader`), `IFolderReader`, `IFileReader`, `IFolderAncestryReader`, `IFolderAncestryBatchReader`, `IFolderHeightReader`, `FolderDepthPolicy`, `IContentNameConflictReader`, `IFolderWriter`, `IFileWriter`와 공통 `IUnitOfWork`, `ITransactionExecutor`, `IClock`을 재사용한다. Space 사용량은 기존 Space 저장 포트로 읽어 `ReleaseUsedStorage`를 호출한 뒤 저장한다. [Repository 공통 계약](../repositories/persistence-repositories.md)

## 선행 변경

코드와 스키마에 남은 변경이다.

- **도메인.** `.llm` 설계대로 `TrashOperation` 도메인 모델과 상태 전이를 만든다. 요청자는 null을 허용하고(기본값 11), 마지막 변경 시각 `UpdatedAt`을 둔다(기본값 10).
  - `ContentLifecycleStatus`에 `Restoring`을 더한다. `DirectoryEntry`에 `BeginRestore(parentFolderId, name, now)`(`TRASHED`→`RESTORING`, 목적지·이름 변경, 작업 참조·`trashedAt` 유지)와 `MarkRestored(now)`(`RESTORING`→`ACTIVE`, 둘 다 지움)를 더하고 `Folder`·`File`에 위임한다(기본값 4).
  - `Folder.BeginRestore`는 자신을 부모로 받으면 `FOLDER_CYCLE`이다. 기존 `Restore`는 하위 항목의 제자리 복원에 쓴다. `Reconstitute`는 `RESTORING`에도 `trashedAt`을 요구한다.
  - 자동 재시도(`Retry`)와 달리 관리자 재시작은 시도 수도 0으로 되돌린다(기본값 17).
- **오류 코드.** `TRASH_INVALID_STATE`, `TRASH_OPERATION_CONFLICT`, `TRASH_RESTORE_NAME_CONFLICT`, `TRASH_STORAGE_DELETE_FAILED`, `TRASH_RETRY_EXHAUSTED`를 추가하고 앞의 셋을 HTTP 카탈로그에 409로 등록한다. 뒤의 둘은 작업의 `lastErrorCode`로만 쓴다. `TRASH_TARGET_NOT_FOUND`는 응답에 쓰지 않으므로 만들지 않는다. UnitOfWork는 활성 작업 부분 유일 인덱스 위반을 `TRASH_OPERATION_CONFLICT`로 바꾼다. Folder·File 유즈케이스에서 정한 `FOLDER_*`·`MOUNT_ARCHIVED`의 카탈로그 등록도 필요하다. 입력 검증용 코드는 400 필드 오류로 나가므로 카탈로그에 등록하지 않는다. [오류 카탈로그](../../src/CloudSharp.Api/Contracts/Mapping/ErrorHttpStatusCodeCatalog.cs)
- **스키마(반영함).** [휴지통 작업 EF 설정](../../src/CloudSharp.Infrastructure/Persistence/Configurations/TrashOperationConfiguration.cs)은 `trash_operations`와 세 enum의 매핑을 정의한다. [디렉터리 항목 EF 설정](../../src/CloudSharp.Infrastructure/Persistence/Configurations/DirectoryEntryConfiguration.cs)은 `directory_entries`의 `(trash_operation_id, mount_id)`를 같은 Mount의 작업에 연결한다.
  - `trash_operations.requested_by_user_id`는 null을 허용하고 `updated_at`을 둔다. `idempotency_key_hash` 열과 그 유일 인덱스는 만들지 않는다(기본값 10·11).
  - `content_lifecycle_status_t`에 `RESTORING`을 넣고 `ux_entries_parent_name_live`·`idx_entries_mount_parent_live`의 조건과 `chk_entries_lifecycle_timestamps`에 반영한다(기본값 4).
- **이름 점유.** `IContentNameConflictReader`·`IContentChildrenReader`가 점유로 보는 상태와 업로드 이름 예약 확인에 `RESTORING`을 더하고, 두 포트의 주석도 고친다(기본값 4).
- **보존 설정.** 휴지통 보존(기본 30일, 1~3650일), 영구 삭제 메타데이터 보존(기본 30일), 끝난 작업 보존(기본 14일)을 Infrastructure의 typed options로 읽고 시작할 때 검증한다. Core의 `TrashRetentionPolicy`(`Policies/Retention`)는 그 값을 받아 계산하며 설정을 직접 읽지 않는다(기본값 16).
- **설계 문서(반영함).** 이 문서의 결정을 다음 문서에 반영했다.
  - `.llm` 휴지통: [TrashOperation 도메인](../../.llm/domains/trash-operation.md)(복원 방식과 범위, 영구 삭제 범위, 앞선 작업 대기, 취소 없음, 작업 단위 이벤트), [휴지통 파이프라인](../../.llm/pipeline/trash.md)(Mount 경로, 잠금, `RESTORING`, Worker의 대기, 보존 정리, 미결 항목), [휴지통·태그 API](../../.llm/api/trash-tags.md)(Mount 경로, 목록 항목과 정렬, 요청의 복원 오류, 응답 필드, 취소·작업 목록 없음), [관리자 API](../../.llm/api/admin-internal.md#31-실패한-휴지통-작업)(실패 작업 목록과 재시작).
  - `.llm` 콘텐츠·데이터: [Folder 도메인](../../.llm/domains/folder.md)·[File 도메인](../../.llm/domains/file.md)·[ShareLink 도메인](../../.llm/domains/share-link.md)의 `RESTORING`, [콘텐츠 테이블](../../.llm/database/content.md)(이름 유일성·목록 인덱스, `trash_operations` 열, 삭제 순서), [데이터베이스 개요](../../.llm/database/README.md)(ENUM, 작업 보존 기간), [업로드 파이프라인](../../.llm/pipeline/upload.md)의 이름 예약 확인.
  - 기획서·인가·계획: [기획서](../../.llm/%EB%B0%B1%EC%97%94%EB%93%9C%20%ED%94%84%EB%A1%9C%EB%8D%95%EC%85%98%20%EC%8B%A0%EA%B7%9C%20%EA%B5%AC%EC%B6%95%20%EA%B8%B0%ED%9A%8D%EC%84%9C.md#72-space-권한)의 TrashOperation 취소와 v1→v2 대응표, [인가 설계](../../.llm/auth/authorization.md#51-본인-탈퇴와-작업-요청자-조건)의 취소 문장, 개발 체크리스트 2.7, [권한 계약](../../contracts/permissions/README.md#휴지통태그공유-endpoint)의 휴지통 경로와 취소 행.
  - 유즈케이스: [Folder](folder-use-cases.md)·[File](file-use-cases.md)·[Content](content-use-cases.md)의 수명 주기 표와 이름 점유, 휴지통 경계, 해결한 추가로 정할 항목. [후속 유즈케이스](../decisions/follow-up-use-cases.md#후속이-아닌-항목)의 v1에서 뺀 기능에 TrashOperation 취소와 비동기 작업 목록을 더했다.
  - [Space와 Mount 권한](../security/permissions.md)은 이미 `FILES_READ`·`FILES_WRITE`를 Mount 범위의 휴지통 권한으로 적고 있어 고치지 않았다.

## 휴지통 기본값

`.llm` 설계와 기존 유즈케이스 문서가 정하지 않았거나, 정한 내용과 다르게 정한 휴지통 동작이다. 모두 확정했다.

| # | 항목 | 결정 | 고르지 않은 대안 |
|---|---|---|---|
| 1 | 휴지통 API의 경로와 Mount 권한 | 목록과 작업 요청을 `GET M/trash`·`POST M/trash-operations`로 옮겨 Mount 필터가 Mount 유효 `FILES_READ`·`FILES_WRITE`를 확인한다. 작업 조회 `GET O`는 Space 경로에 둔다. 태그 교체·공유 링크를 `M` 아래로 옮긴 것과 같은 이유다. 휴지통은 Mount마다 따로 보며, Seafile의 라이브러리 휴지통, Google Drive의 공유 드라이브 휴지통과 같다. | `S` 경로를 유지한다. 목록은 CT-04처럼 페이지마다 읽을 수 있는 Mount를 계산하고, 요청은 대상의 Mount 권한을 유즈케이스가 계산한다. Space 전체 휴지통을 한 화면에 보지만 인가 계산을 유즈케이스에 다시 둔다. |
| 2 | 작업 겹침과 요청 잠금 | 진행 중인 작업은 멈추지 않는다. 대상·조상이 중간 상태이면 409 `TRASH_OPERATION_CONFLICT`이고, 저장 시 겹친 요청도 같은 오류다. 폴더 대상 아래에 끝나지 않은 작업이 있으면 요청은 받아 루트를 바로 중간 상태로 바꾸고, Worker가 먼저 만들어진 그 작업들이 끝난 뒤에 처리한다. 폴더 대상 요청은 세 유형 모두 Mount 배타 잠금, 파일 대상 요청은 공유 잠금을 쓴다. 동시에 처리되는 작업의 트리가 겹치지 않으므로 Worker는 Mount를 잠그지 않는다. | (a) 하위에 끝나지 않은 작업이 있으면 409로 거절한다(이전 제안). 규칙은 단순하지만, 파일을 지운 직후 그 폴더를 지우는 흔한 흐름이 실패해 사용자가 다시 요청해야 한다. (b) 새 작업이 앞선 작업을 멈추고 이어받는다. 반쯤 처리된 트리를 마무리할 규칙이 작업 조합마다 필요하다. 지운 객체는 되돌릴 수 없어 PURGE는 멈출 수 없고, RESTORE는 원래 위치를 저장하지 않아 되돌릴 수 없다. 앞선 작업이 끝났는지에 따라 결과가 달라지고, 다른 사용자의 작업을 `OPERATIONS_MANAGE` 없이 끊게 된다. (c) 겹침을 그대로 허용한다. 복원 중인 하위가 휴지통 트리 아래에서 `ACTIVE`가 되거나, 영구 삭제가 처리 중인 하위에서 멈출 수 있다. |
| 3 | 하위 항목을 대상으로 한 작업 | 휴지통 목록에 나오지 않는 하위 항목도 PublicId로 RESTORE·PURGE할 수 있다. 원래 부모가 휴지통에 있으므로 복원에는 다른 목적지를 지정해야 한다. 꺼낸 항목은 원래 루트의 복원·영구 삭제에서 빠진다. | 휴지통 루트만 받는다. 목록과 맞지만 요청마다 루트인지 확인해야 하고, 큰 폴더에서 일부만 꺼낼 수 없다. |
| 4 | 복원 방식 | RESTORE 요청이 목적지의 위치·순환·깊이·이름 충돌을 확인하고, 루트를 바로 목적지와 이름으로 옮겨 새 상태 `RESTORING`으로 바꾼다. `RESTORING`은 `TRASHING`처럼 이름을 점유하고 트리 아래의 쓰기·접근을 막으며, 검색 조건에는 더하지 않는다. Worker는 하위만 제자리에서 복원하고 루트를 마지막에 `ACTIVE`로 바꾼다. 복원 충돌은 202 뒤 작업 `FAILED`가 아니라 요청의 409이며, 목적지를 작업에 저장할 필요가 없다. | (a) 기존 설계대로 루트 상태를 두고 Worker가 하위와 루트를 복원하며, 충돌하면 작업을 `FAILED`(`TRASH_RESTORE_NAME_CONFLICT`)로 둔다. 처리 중 목적지에 같은 이름이 생기면 하위만 복원된 채 루트가 실패한다. 목적지·이름을 담을 열과 깊이 초과 작업 오류 코드도 필요하다. (b) 요청에서 루트를 바로 `ACTIVE`로 바꾼다. 처리 중 빈 폴더가 보이고, 그 안의 쓰기가 하위 복원과 이름이 충돌한다. |
| 5 | 복원 범위 | 루트와 같은 TRASH 작업으로 들어간 하위 항목만 복원한다. 루트보다 먼저 따로 휴지통에 들어간 항목은 남아 자기 루트로 목록에 나온다. Windows 휴지통과 같은 결과다. | 루트 아래의 휴지통 항목을 모두 복원한다. 사용자가 따로 지운 항목까지 되살아나고, 그 항목의 작업 참조를 따로 정리해야 한다. |
| 6 | 영구 삭제 범위 | 루트 아래의 `PURGED`가 아닌 항목을 모두 영구 삭제한다. 따로 휴지통에 들어간 하위 항목도 지운다. | 같은 TRASH 작업의 항목만 지운다. 따로 들어간 항목이 영구 삭제된 폴더 아래에 남아 원래 위치로 복원할 수 없고, 메타데이터 정리가 그 항목을 기다려야 한다. |
| 7 | 휴지통 목록 정렬 | 기본 `TRASHED_AT` 내림차순이다. `type=ALL`이면 폴더 그룹을 먼저 두고, `SIZE`에서 폴더 그룹은 `NAME`으로 정렬한다(CT-01·02와 같은 규칙). | 폴더 그룹 없이 정렬 값만 쓴다. 방금 지운 파일이 폴더보다 위에 오지만, `SIZE`에서 폴더 위치를 따로 정해야 하고 콘텐츠 목록과 규칙이 갈린다. |
| 8 | 휴지통 항목 필드 | API 설계 항목에 `ancestors`(원래 부모의 현재 위치)와 `sizeBytes`(파일만)를 더한다. 원래 위치를 보여 주려고 항목마다 FD-02를 부르지 않아도 되고, `SIZE` 정렬의 기준이 보인다. `ancestors`는 검색과 같은 일괄 조회로 채운다. | API 설계대로 `originalParentFolderPublicId`만 준다. |
| 9 | 휴지통 항목 찾기 | 휴지통 목록은 루트만 담고, 이름 조건과 휴지통 폴더의 하위 보기를 두지 않는다. 하위 항목은 상세로 볼 수 있다. | `q` 이름 조건을 둔다(루트에만 적용). 또는 `GET M/trash/{folderPublicId}/children`으로 복원 전에 내용을 본다(Seafile 방식). 둘 다 저장소 쿼리와 인덱스가 늘어난다. |
| 10 | 작업 응답 필드 | `processedCount`는 목표 상태로 바꾼 항목 수(루트 포함)이며, 전체 수(`total_count`)는 채우지 않는다. `lastErrorCode`는 마지막 실패 원인이며 `COMPLETED`에서 지운다. `updatedAt`은 마지막 상태·진행 변경 시각이며 `trash_operations`에 `updated_at` 열을 더한다. | `updatedAt`을 `completed_at`·`started_at`·`created_at` 중 늦은 값으로 계산한다. 열은 늘지 않지만 batch 진행이 반영되지 않는다. 또는 응답에서 뺀다. 진행률은 Worker가 시작할 때 대상 수를 세어 `totalCount`로 줄 수도 있다. 큰 폴더의 진행 막대를 그릴 수 있지만 트리를 한 번 더 읽고, 작업 목록이 없어 쓸 곳이 적다. |
| 11 | 자동 영구 삭제의 요청자와 멱등 키 | TR-07이 만든 PURGE 작업은 요청자가 없다(`requested_by_user_id` null). 조회는 `OPERATIONS_MANAGE`만 할 수 있고 감사 행위자는 시스템이다. `trash_operations.idempotency_key_hash`와 그 유일 인덱스는 공통 멱등 기록(`idempotency_requests`)과 겹치므로 뺀다. | 원래 TRASH 요청자를 기록하고 합성 키를 넣는다. 열은 그대로지만 사용자가 영구 삭제한 것처럼 감사에 남는다. |
| 12 | 보관 상태의 Worker | 접수된 작업과 TR-07은 Space·Mount가 보관되어도 진행한다. 사용자 쓰기가 아닌 시스템 처리이기 때문이며 FL-04·TG-08과 같다. `Space.ReleaseUsedStorage`도 보관 중 정리를 허용한다. | 보관 중에는 멈추고 재활성화 뒤 처리한다. 보관 중에는 복원도 할 수 없으므로 보존 기간이 사실상 늘어나고, 접수된 작업의 루트가 중간 상태에 오래 남는다. |
| 13 | 작업 취소 | v1에는 TrashOperation 취소를 두지 않는다. 휴지통 이동은 끝난 뒤 RESTORE로, 복원은 끝난 뒤 TRASH로 되돌린다. PURGE는 되돌릴 수 없다. Worker가 가져가기 전의 대기는 짧아 취소의 실익이 적다. | 시도하기 전(`PENDING`, 시도 0회)의 작업만 취소한다. 루트의 중간 상태를 되돌리는 도메인 행위와 `CANCELED` 상태가 필요하고, RESTORE는 옮기기 전 위치와 이름을 따로 저장해야 한다. |
| 14 | 이벤트와 감사 범위 | Outbox에는 작업 단위 이벤트(`TrashOperationRequested`, 완료 시 `TreeTrashed`·`TreeRestored`·`TreePurged`, 실패 시 `TrashOperationFailed`)만 남긴다. 하위 항목마다 File·Folder 이벤트를 남기거나 batch마다 `TrashOperationProgressed`를 남기지 않는다. 감사는 TRASH·PURGE 요청(TR-07 포함)과 관리자 재시작(TR-11)에 남기고, 복원 요청과 영구 삭제 완료는 남기지 않는다. 감사 기록에는 행위자, Space·Mount, 작업 유형과 작업 PublicId, 대상 유형과 PublicId, 결과를 담는다. | 하위 항목마다 이벤트를 남긴다. 큰 트리에서 이벤트가 항목 수만큼 늘어난다. 감사에 복원 요청과 영구 삭제 완료도 남긴다. 되살린 사람과 실제 삭제 시각이 작업 기록보다 오래 남지만 AuditEvent의 v1 범위를 넓혀야 한다. |
| 15 | 끝난 작업 행의 정리 | `COMPLETED`이고 끝난 지 14일이 지난 작업 중, 참조하는 항목이 없거나 `PURGED` 항목만 참조하는 작업을 지운다. `TRASHED`·`RESTORING` 항목이 참조하는 작업과 `FAILED` 작업은 지우지 않는다. | 설계대로 끝난 작업을 14일 뒤 참조를 null로 바꿔 지운다. 30일 보존 중인 휴지통 루트를 판별할 수 없고 복원 범위를 잃는다. |
| 16 | 보존 기간 설정 | 휴지통 보존 기간은 배포 설정(typed options)이며 기본 30일, 허용 범위는 1~3650일이다. 범위를 벗어나면 서버가 시작하지 않는다. 바꾸면 이미 휴지통에 있는 항목에도 적용되므로, 줄이면 새 기준을 넘은 루트가 다음 TR-07에서 한꺼번에 영구 삭제된다. 영구 삭제 메타데이터 보존(30일)과 끝난 작업 보존(14일)도 같은 설정 묶음에 둔다. 기획서의 운영 설정 원칙(typed options와 시작 시 검증)과 같다. | (a) 바이러스 스캔 설정처럼 관리자가 실행 중에 바꾸는 시스템 설정. 재시작 없이 바꾸고 변경이 감사되지만 설정 저장소·관리자 API·캐시가 필요하다. (b) Space별 보존 기간. Space마다 다르게 둘 수 있지만 필드·API·화면이 늘어 v1 범위를 넘는다. |
| 17 | 재시도를 다 쓴 작업의 복구 | 시스템 관리자가 관리자 API로 Space 구분 없이 `FAILED` 작업을 조회하고(TR-10), 원인을 고친 뒤 `reason`과 함께 다시 시작한다(TR-11). 재시작은 시도 수를 0으로 되돌려 `PENDING`으로 바꾸고 AuditEvent를 남긴다. 작업에 ETag가 없으므로 상태로 경합을 막는다. 소진되면 Error 로그와 지표로 경보를 건다. 작업을 되돌리거나 포기하는 기능은 두지 않는다. | (a) 운영 스크립트로 DB를 직접 고친다. 만들 것은 없지만 실수하기 쉽고 감사가 남지 않는다. (b) 소진된 뒤에도 하루 간격으로 계속 자동 재시도한다. API는 필요 없지만 원인이 그대로면 계속 실패하고 운영자가 알아차리기 어렵다. |
| 18 | 진행 중인 작업 찾기 | 작업 목록 API를 두지 않는다. 클라이언트는 202 응답의 작업 PublicId로 TR-05를 조회하고, ID를 잃으면 대상의 `lifecycleStatus`로 진행 중임만 본다. 사용자에게 재시도·취소가 없고 소진된 작업은 관리자가 처리하므로, 실패를 보여 줘도 사용자가 할 수 있는 일이 없다. Upload도 ID로만 조회하므로 두 비동기 작업의 계약이 같다. | (a) `GET S/trash-operations` 작업 목록(기본 본인 작업, `OPERATIONS_MANAGE`면 전체). 진행률과 실패를 언제든 보지만 Upload와 계약이 갈린다. (b) 항목 상세·목록에 진행 중인 작업 PublicId를 담는다. File·Folder·Content 응답이 바뀌고, 숨겨지는 `PURGING` 항목은 다루지 못한다. |

## 추가로 정할 항목

- **Worker 설정.** 최대 시도 수, 재시도 간격, batch 크기, lease 길이, TR-07·TR-08·TR-09의 실행 주기와 "오래 `PENDING`"의 기준을 Worker 설계에서 정한다. 큰 트리의 처리 시간은 P2-09 시험으로 잰다. lease 길이는 `trash` 그룹의 lease로 정했다. 나머지는 지금 코드의 [기본값](../../src/CloudSharp.Api/Workers/README.md#설정)이 있고, batch 크기 100과 TR-08 주기 1분은 제안이다. TR-07·TR-09의 주기는 아직 없다.
- **Space 삭제와의 순서.** 진행 중인 작업과 Space 삭제 정리의 순서, 삭제 중인 Space의 작업 상태를 Space 삭제 완료 설계에서 정한다.

## 검증 기준

- **요청.** 세 유형 모두 202, `PENDING` 작업, `Location`을 반환하고, 루트가 같은 트랜잭션에서 `TRASHING`·`RESTORING`·`PURGING`이 된다. 같은 대상·유형의 재요청은 진행 중인 작업을 반환한다. 같은 키·입력은 최초 202를 재생하고 다른 입력은 409이며, 롤백된 요청은 멱등 기록을 남기지 않는다.
- **상태.** `TRASHED` 대상의 TRASH와 `ACTIVE` 대상의 RESTORE·PURGE는 409 `TRASH_INVALID_STATE`, `PURGING`·`PURGED` 대상은 404다. 대상이나 조상이 다른 작업의 중간 상태이면 409 `TRASH_OPERATION_CONFLICT`이고, 그 작업이 끝나면 같은 요청이 성공한다.
- **대기.** 폴더 아래에 끝나지 않은 작업이 있어도 요청은 202이고 루트가 바로 중간 상태가 된다. 앞선 작업은 멈추지 않는다. 뒤 작업은 앞선 작업이 끝날 때까지 시도 수가 오르지 않은 `PENDING`으로 남았다가 이어서 처리된다. 하위 폴더를 복원하는 중에 상위 폴더를 휴지통으로 보내면 복원된 폴더도 함께 휴지통에 들어가고, 상위 폴더를 복원하면 함께 돌아온다. 앞선 작업이 소진되면 뒤 작업도 기다린다.
- **차단.** TRASH 요청 직후 트리 아래의 생성·이동·업로드 finalize·태그 교체·원문 접근이 거부되고, 발급된 grant는 다음 Range 요청부터 거부된다. `RESTORING` 동안 목적지 이름이 점유되고 트리 아래의 쓰기가 거부된다.
- **복원.** 생략은 원래 위치, null은 Mount 최상위, PublicId는 그 폴더로 복원한다. 원래 부모가 휴지통에 있으면 409 `FOLDER_INVALID_STATUS`, 이름이 같으면 409 `TRASH_RESTORE_NAME_CONFLICT`이며 `restore.name`으로 다시 요청하면 성공한다. 다른 목적지로 옮겨 100단계를 넘으면 409 `FOLDER_DEPTH_EXCEEDED`이고, 원래 위치와 Mount 최상위로는 깊이 때문에 실패하지 않는다. 같은 TRASH 작업의 하위만 복원되고 따로 들어간 하위 항목은 휴지통 목록에 남는다. 태그·검사 판정·공유 링크가 돌아온다.
- **영구 삭제.** 저장소 삭제가 실패하면 그 파일이 `PURGING`에 남고 작업이 `TRASH_STORAGE_DELETE_FAILED`로 실패하며, 재시도 뒤 성공한다. Space 사용량은 `PURGED`가 된 파일만큼만 줄고 대상 공유 링크가 폐기된다. 따로 들어간 하위 항목도 함께 지워지며, `PURGING`·`PURGED`가 된 항목은 상세에서 404다.
- **Worker.** 큰 트리를 batch로 처리한다. 멈춘 작업을 lease 만료 뒤 같은 인스턴스가 인계해도 새 회차의 `WorkerId`로 이어서 처리하며 항목을 중복 변경하지 않는다. lease를 잃은 batch는 롤백되고, 검사 판정과 버전이 충돌한 batch는 다시 처리된다. 루트가 마지막에 바뀌며, 접수 뒤 Mount를 보관해도 작업이 끝난다.
- **전달 유실 의심.** 발행 후 유예 시간이 지나도 `trash` 그룹의 실행 이력이 없으면 TR-08은 경보만 보낸다. 작업과 원본 이벤트의 상태가 유지되며 추가 발행은 없다.
- **목록.** 루트만 나오고 하위 항목과 처리 중인 항목은 나오지 않으며, 따로 들어간 하위 항목은 자기 루트로 나온다. 정렬·방향·폴더 그룹·PublicId tie-breaker, 다른 조건에 재사용한 cursor의 400, `purgeEligibleAt = trashedAt + 보존 기간`, `ancestors`의 순서를 확인한다. 큰 휴지통 트리가 있어도 읽는 행이 루트 수에 비례한다.
- **인가.** `VIEWER`의 TR-02~04와 `FILES_READ`를 거부한 덮어쓰기에서의 TR-01은 404다. 보관된 Space·Mount에서 TR-01은 성공하고 TR-02~04는 409다. TR-05는 본인 작업을 `FILES_WRITE` 없이 볼 수 있고, 타인 작업은 `OPERATIONS_MANAGE`가 있어야 하며 없으면 404다. 보존 Worker의 작업은 `OPERATIONS_MANAGE`로만 보인다.
- **관리자.** `SYSTEM_ADMIN`이 아니면 TR-10·11이 거부된다. TR-10은 Space 구분 없이 `FAILED` 작업만 보여 준다. TR-11은 `reason`이 없으면 400이고, `FAILED`가 아니거나 같은 재시작을 반복하면 409다. 재시작한 작업은 시도 수가 0이 되고 앞선 작업 대기를 거쳐 끝까지 처리되며, 사유가 AuditEvent에 남는다.
- **보존과 정리.** 보존 기간이 지난 루트는 보관된 Space·Mount에서도 자동으로 영구 삭제되고 `DELETING` Space는 건너뛴다. 사용자 복원과 경합하면 한쪽만 성공한다. `PURGED` 메타데이터는 30일 뒤 FK 순서로 지워지고, 휴지통 항목이 참조하는 작업과 `FAILED` 작업은 남는다. [기존 Folder 도메인 테스트](../../tests/CloudSharp.Core.Tests/Domain/Folders/FolderTests.cs) · [기존 File 도메인 테스트](../../tests/CloudSharp.Core.Tests/Domain/Files/FileTests.cs)
