# Folder 유즈케이스

CloudSharp Production v1에서 Mount 안의 논리 폴더를 탐색·생성하고 이름을 바꾸거나 옮기는 유즈케이스를 다룬다. 휴지통 이동·복원·영구 삭제는 TrashOperation이 맡으며, 이 문서는 그 경계만 정한다. [Folder 도메인 설계](../../.llm/domains/folder.md) · [콘텐츠 API 설계](../../.llm/api/content-transfer.md#2-folder) · [콘텐츠 테이블](../../.llm/database/content.md) · [Folder 도메인 코드](../../src/CloudSharp.Core/Domain/Folders/Folder.cs) · [Mount 유즈케이스](mount-use-cases.md)

현재 Core에는 `Folder`와 공통 모델 `DirectoryEntry`만 있다. 유즈케이스·저장소·endpoint는 아직 없으며, 아래 계약을 구현 기준으로 삼는다.

## 공통 규칙

- `S`는 `/api/v2/spaces/{spacePublicId}`, `M`은 `S/mounts/{mountPublicId}`, `F`는 `M/folders/{folderPublicId}`다. 행위자는 활성 계정의 Session 사용자다. 설계상 MCP(`files:read`·`files:write`)도 허용 대상이지만 연결은 후속 작업이다.
- **인가.** 모든 경로는 `MountAuthorizationFilter`로 Mount 유효 권한을 확인하고, 유즈케이스는 `AuthorizedMountContext`를 받는다. 조회에는 `FILES_READ`, 변경에는 `FILES_WRITE`가 필요하다. 콘텐츠 경로는 권한 부족을 미존재와 같은 `404 RESOURCE_NOT_FOUND`로 마스킹한다(`maskPermissionDenied: true`). 조회는 Space와 Mount가 `ACTIVE`·`ARCHIVED`일 때, 변경은 둘 다 `ACTIVE`일 때 허용한다. [콘텐츠 권한 계약](../../contracts/permissions/README.md#콘텐츠전송-endpoint) · [Mount 유효 권한](../security/permissions.md#mount-유효-권한-계산)
- **폴더별 ACL 없음.** 같은 Mount의 폴더는 모두 Mount 유효 권한을 공유한다. 쓰기 버튼 표시처럼 화면에 필요한 권한은 Mount 상세의 `myAccess`로 판단한다. 유즈케이스는 권한을 다시 검사하지 않는다.
- **소속.** 폴더 PublicId는 경로의 Mount 안에서만 해석한다. 다른 Mount·Space의 폴더나 파일의 PublicId를 경로나 본문(`parentFolderPublicId`)에 넣으면 미존재와 같은 404다. 따라서 다른 Mount로는 이동할 수 없다.
- **이름.** trim 후 1~255자이며 `.`, `..`, `/ \ < > : " | ? *`, 제어 문자는 쓸 수 없다. 비교 이름은 trim한 이름의 `ToUpperInvariant` 결과다. Mount 최상위와 각 폴더 아래는 각각 하나의 이름 공간이며 파일과 폴더가 함께 쓴다. [이름 규칙 코드](../../src/CloudSharp.Core/Domain/DirectoryEntries/DirectoryEntry.cs)
- **수명 주기.** 폴더 자신의 상태에 따라 아래 표처럼 처리한다. 쓰기에는 대상 폴더와 목적지 폴더뿐 아니라 그 조상도 모두 `ACTIVE`여야 한다. 그래서 휴지통 처리 중인 조상 아래에서는 생성·변경이 막힌다.

| 폴더 상태 | 상세(FD-02) | 부모 위치의 목록 | 하위 목록(FD-03) | 변경(FD-05)·부모로 지정 |
|---|---|---|---|---|
| `ACTIVE` | 200 | 표시 | 200 | 조상이 모두 `ACTIVE`이면 허용, 아니면 409 |
| `TRASHING` | 200 | `lifecycleStatus`와 함께 표시 | 409 | 409 |
| `TRASHED` | 200 | 표시하지 않음(휴지통 목록에서 조회) | 409 | 409 |
| `PURGING`·`PURGED` | 404 | 표시하지 않음 | 404 | 404 |

표의 409는 모두 `FOLDER_INVALID_STATUS`다. 목록에는 그 위치의 이름을 점유한 항목, 즉 DB 이름 유일성 인덱스가 다루는 `ACTIVE`·`TRASHING` 항목이 나온다.

## 유즈케이스 목록

| ID | 유즈케이스 | API | 행위자·조건 | 성공 결과 |
|---|---|---|---|---|
| FD-01 | Mount 최상위 항목 목록 조회 | `GET M/children` | `FILES_READ` | 200, `items`, `nextCursor` |
| FD-02 | 폴더 상세 조회 | `GET F` | `FILES_READ` | 200, 폴더 상세와 ETag |
| FD-03 | 폴더 하위 항목 목록 조회 | `GET F/children` | `FILES_READ`, `ACTIVE` 폴더 | 200, `items`, `nextCursor` |
| FD-04 | 폴더 생성 | `POST M/folders` | `FILES_WRITE`, 활성 Space·Mount, `Idempotency-Key` | 201, 폴더 상세, `Location: F`, `ETag: "v1"` |
| FD-05 | 폴더 이름 변경·이동 | `PATCH F` | `FILES_WRITE`, 활성 Space·Mount, 폴더 `If-Match` | 200, 변경된 상세와 ETag |

폴더 `DELETE`는 두지 않는다. 휴지통 이동·복원·영구 삭제는 `S/trash-operations`가 비동기로 처리한다. [휴지통 API 설계](../../.llm/api/trash-tags.md#3-trashoperation-생성)

## 조회

- **FD-01·FD-03 목록.** 두 경로는 같은 유즈케이스와 응답 형식을 쓰고 부모가 null인지만 다르다. FD-03은 같은 Mount의 `ACTIVE` 폴더에만 허용한다. query는 `type`(`ALL`·`FILE`·`FOLDER`, 기본 `ALL`), `sort`(`NAME`·`SIZE`·`UPDATED_AT`, 기본 `UPDATED_AT`), `direction`(`ASC`·`DESC`, 기본 `DESC`), `limit`(기본 50, 1~100), `cursor`다.
- **정렬.** `type=ALL`이면 방향과 관계없이 폴더 그룹을 먼저 반환한다. `NAME`은 비교 이름으로 정렬한다. 폴더에는 크기가 없으므로 `SIZE` 정렬에서도 폴더 그룹은 `NAME`으로 정렬한다. 정렬 값이 같으면 PublicId에 같은 방향을 적용한다. 폴더의 `updatedAt`은 폴더 자신의 이름·위치·상태가 바뀐 시각이며 하위 항목이 바뀌어도 그대로다.
- **cursor.** 저장 계층은 그룹·정렬 값·PublicId만 담은 위치 토큰을 만든다. API의 `PageCursor`가 이 토큰을 요청자·Space·Mount·폴더·`type`·`sort`·`direction`에 묶어 서명한다. 다른 조건에 재사용하면 400 `CURSOR_INVALID`다. 페이지마다 필터가 최신 권한을 다시 평가하며, 그 사이 폴더가 휴지통으로 가면 409다. [공통 cursor 계약](../../.llm/api/common-contract.md#7-cursor-pagination)
- **항목.** 폴더 항목은 `entryType`, `publicId`, `parentFolderPublicId`, `name`, `lifecycleStatus`, `updatedAt`을 담는다. 파일 항목은 API 설계의 파일 필드를 쓰며, 파일 전용 필드를 폴더 항목에 null로 넣지 않고 OpenAPI `oneOf`로 나눈다. 파일은 Upload finalize 이후에만 생기므로 첫 구현에서는 폴더 항목 계약을 먼저 고정한다. 파일 항목의 `previewStatus`·`tags` 산정은 [File 유즈케이스](file-use-cases.md#목록-항목)에서 정하고, 이 목록은 같은 projection을 쓴다. [콘텐츠 목록 API](../../.llm/api/content-transfer.md#3-콘텐츠-목록)
- **FD-02 상세.** `folderPublicId`, `spacePublicId`, `mountPublicId`, `parentFolderPublicId`(최상위는 null), `name`, `lifecycleStatus`, `createdAt`, `updatedAt`을 반환한다. ETag는 함께 읽은 폴더 버전으로 만든다. 하위 항목이 추가·삭제되어도 폴더 버전은 바뀌지 않는다. 따라서 다른 사용자의 업로드 때문에 이름 변경이 412로 실패하지 않는다. FD-04·FD-05의 응답도 같은 형식이다.
- 조회에는 트랜잭션과 잠금을 쓰지 않는다. 폴더 확인과 목록 조회 사이에 휴지통 요청이 끼어들어도 이미 확인한 한 페이지를 보여 줄 뿐이다.

## 변경 흐름과 트랜잭션

1. **Mount 트리 잠금.** 콘텐츠 쓰기는 트랜잭션 첫 단계에서 대상 Mount 행을 잠그고, 잠근 행으로 Mount의 Space 소속과 `ACTIVE` 상태를 다시 확인한다. 폴더 생성, 이름만 바꾸는 FD-05, 파일 생성·이름 변경·이동, 업로드 예약은 공유 잠금(`FOR SHARE`)을 쓴다. 파일은 하위 항목이 없으므로 이동도 공유 잠금이면 된다. 부모를 보낸 FD-05와 TrashOperation의 TRASH·RESTORE 요청은 배타 잠금(`FOR NO KEY UPDATE`)을 쓴다.
   - 이 잠금으로 조상 사슬 검사와 순환 검사가 같은 Mount의 폴더 이동·휴지통 요청과 겹치지 않는다. Mount 보관·설정 변경과도 직렬화되므로 보관 뒤에 커밋되는 쓰기가 없다. Mount 행이 쓰기 경합 지점이 되지만 v1 단일 서버 규모에서는 허용한다.
   - 휴지통 Worker의 하위 항목 batch와 조회는 잠그지 않는다. Space 행은 업로드 용량 예약이 자주 갱신하므로 잠그지 않고, 같은 트랜잭션에서 상태만 다시 읽는다(Mount 유즈케이스와 같은 방식). 그래서 Space 보관과 겹친 진행 중 쓰기는 보관 직후 커밋될 수 있다. [기존 Mount 변경 흐름](../../src/CloudSharp.Core/UseCases/Mounts/MountMutationWorkflow.cs)
2. **위치 확인.** 부모를 지정하면 같은 Mount에서 폴더를 찾는다. 없거나, 파일이거나, `PURGING`·`PURGED`이면 404다. 부모와 그 조상이 모두 `ACTIVE`가 아니면 409 `FOLDER_INVALID_STATUS`다. 부모를 생략하거나 null로 보내면 Mount 최상위다.
3. **이름 충돌.** 목적지 위치에 비교 이름이 같은 (a) `ACTIVE`·`TRASHING` 파일·폴더나 (b) 만료 전 `ACTIVE` 업로드 예약이 있으면 409 `FOLDER_NAME_CONFLICT`다. 자기 자신은 제외하므로 대소문자만 바꾸는 이름 변경은 성공한다. `TRASHED` 항목은 이름을 점유하지 않는다.
   - (a)는 DB 부분 유일 인덱스 `ux_entries_parent_name_live`가 최종 판정하며, 저장 시 위반도 같은 오류로 변환한다.
   - (b)는 사전 확인이다. 동시에 생성된 예약과의 충돌은 Upload finalize가 처리한다. (b) 확인은 Upload 구현과 함께 연결한다. [예약 유일성](../../.llm/domains/file-reservation.md#동시성트랜잭션)
4. **FD-04 생성.** 본문은 `name`과 선택 필드 `parentFolderPublicId`다. 공유 잠금, Space·Mount 재확인, 위치 확인, 이름 충돌 확인 순서로 진행한다. `Folder.Create`에 Space·Mount·부모의 내부 ID, 요청자 사용자 ID, 이름, `IClock.UtcNow`를 넘겨 `ACTIVE`, 버전 1의 폴더를 만든다. `directory_entries`·`folders` 행과 멱등 완료 기록을 한 트랜잭션에 커밋한다.
   - `Idempotency-Key`는 요청자·메서드·`M/folders` 경로에 묶고, 지문은 미디어 타입·부모(생략은 null)·이름으로 만든다. Mount 필터가 멱등 필터보다 먼저 실행되므로 재생에도 최신 쓰기 자격이 필요하다.
   - 같은 입력의 완료 요청은 최초 201 본문·`Location`·ETag를 재생한다. 다른 입력은 409 `IDEMPOTENCY_KEY_REUSED`, 처리 중인 동일 요청은 409 `IDEMPOTENCY_REQUEST_IN_PROGRESS`다. [멱등 키 구현](../../src/CloudSharp.Api/README.md#idempotency-key)
5. **FD-05 변경.** 본문은 `name`, `parentFolderPublicId` 중 하나 이상을 받으며 `name: null`은 400이다. `parentFolderPublicId`를 생략하면 현재 위치를 유지하고, null이면 Mount 최상위로, PublicId면 같은 Mount의 해당 폴더로 옮긴다. API는 생략과 null을 구분해 바인딩한다(`UpdateMountRequest`와 같은 방식).
   - 처리 순서는 잠금(부모를 보냈으면 배타) → Space·Mount 재확인 → 대상 폴더 조회(404) → `If-Match` 대조(412) → 대상과 조상의 `ACTIVE` 확인(409) → 부모를 보냈으면 목적지 확인과 순환 검사 → 이름 충돌 확인이다.
   - 목적지가 자신이거나 자신의 하위 폴더면 409 `FOLDER_CYCLE`이다. 하위 항목은 부모 참조를 그대로 유지하므로 폴더 행 하나만 바뀌고 물리 저장소는 움직이지 않는다.
6. **저장과 응답.** 실제로 바뀐 경우에만 버전과 `updatedAt`을 올리고, 조회 때 관찰한 버전을 낙관적 동시성 원본 값으로 저장한다. 이름과 위치가 같은 요청은 저장하지 않고 현재 ETag와 함께 200을 반환한다. 클라이언트는 ETag의 증가 폭에 의존하지 않는다. 도메인 설계의 `FolderCreated`·`FolderRenamed`·`FolderMoved` 이벤트는 Outbox를 구현한 뒤 같은 트랜잭션에 기록한다.

## 오류 계약

| 상황 | API 결과 |
|---|---|
| 잘못된 UUID·필드·query 값, 빈 PATCH, `name: null`, 이름 규칙 위반, 잘못된 `If-Match` 형식 | 400 `REQUEST_VALIDATION_FAILED`(이름 오류는 `name`/`CONTENT_NAME_INVALID`) |
| 위조됐거나 조회 조건과 맞지 않는 cursor | 400 `CURSOR_INVALID` |
| Session 인증 실패 | 401 공통 인증 오류 |
| Space·Mount·폴더 미존재, 다른 Mount·Space의 폴더, 폴더 자리의 파일 PublicId, `MOUNT_VIEW`·`FILES_READ`·`FILES_WRITE` 부족, `PURGING`·`PURGED` 폴더 | 404 `RESOURCE_NOT_FOUND` |
| 대상·목적지 폴더나 그 조상이 `ACTIVE`가 아님 | 409 `FOLDER_INVALID_STATUS` |
| 자신이나 하위 폴더로 이동 | 409 `FOLDER_CYCLE` |
| 목적지에 비교 이름이 같은 파일·폴더·업로드 예약이 있음 | 409 `FOLDER_NAME_CONFLICT` |
| 보관된 Space·Mount에 쓰기 | 409 `SPACE_ARCHIVED`·`MOUNT_ARCHIVED` |
| 멱등 키를 다른 입력에 재사용했거나 동일 요청이 처리 중 | 409 `IDEMPOTENCY_KEY_REUSED`·`IDEMPOTENCY_REQUEST_IN_PROGRESS` |
| 폴더 ETag 불일치 또는 저장 시 버전 충돌 | 412 `PRECONDITION_FAILED` |
| FD-05의 `If-Match` 누락 | 428 `PRECONDITION_REQUIRED` |
| PostgreSQL 가용성 장애 | 503 `DEPENDENCY_UNAVAILABLE` |

필터는 Space 접근 자격, Space 상태, Mount 소속, `MOUNT_VIEW`, Mount 상태, 요구 권한 순서로 확인한다. 그래서 `FILES_WRITE`가 없는 사용자도 보관된 Space나 Mount에 쓰기를 요청하면 409를 받는다. `MOUNT_VIEW`가 없으면 Mount 상태와 관계없이 404다. 도메인의 시각·버전 불변 조건 위반(`CONTENT_INVALID_STATE`)은 409 `REQUEST_CONFLICT`로 변환한다. [Mount 인가 정책](../../src/CloudSharp.Core/Policies/Authorization/MountAuthorizationPolicy.cs)

## 휴지통·업로드와의 경계

- **휴지통.** TRASH 요청은 배타 잠금 안에서 대상과 조상이 `ACTIVE`인지 확인하고 `BeginTrash`로 루트를 즉시 `TRASHING`으로 바꾼다. Worker는 하위 항목을 batch로 처리하고, 루트의 `MarkTrashed`는 하위 처리가 끝난 뒤에 해야 그동안 하위 변경이 막힌다. RESTORE는 목적지를 생략하면 원래 부모로, null이면 Mount 최상위로 `Restore`하며 이 문서의 위치 확인·순환 검사·이름 충돌 규칙을 그대로 쓴다. 충돌하면 이름을 자동으로 바꾸지 않고 작업을 `FAILED`로 둔다. PURGE는 `TRASHED → PURGING → PURGED` 순서로 진행하고, 폴더 행은 보존 기간이 지난 뒤 하위부터 hard delete한다. [TrashOperation 도메인](../../.llm/domains/trash-operation.md)
- **업로드.** Upload 생성과 finalize는 공유 잠금 안에서 대상 폴더와 조상이 `ACTIVE`인지 확인한다. 업로드 중 대상 폴더가 휴지통으로 가면 finalize가 실패해야 하며, 휴지통 트리 아래에 `ACTIVE` 파일을 만들지 않는다. 예약의 비교 이름은 폴더와 같은 정규화를 쓴다.
- **루트와 Space.** Mount가 트리의 루트이며 루트 폴더 행은 없다. Mount는 휴지통 대상이 아니므로 루트 삭제는 구조적으로 불가능하다. 같은 Space 보장은 Mount 범위의 PublicId 해석과 `(mount_id, space_id)`·`(parent_folder_id, mount_id)` 복합 FK가 맡는다. 이로써 기획서 PFR-006(동일 Space 보장, 순환 이동·루트 삭제 차단)을 충족한다.

## Core 구현 계약

| 유즈케이스 | 입력 | 결과 |
|---|---|---|
| `ListContentChildrenUseCase` (FD-01·03) | `ListContentChildrenQuery(Mount, FolderPublicId?, Cursor, Limit, Type, Sort, Descending)` | `ContentChildrenPageDto(Items, NextCursor)` |
| `GetFolderUseCase` (FD-02) | `GetFolderQuery(Mount, FolderPublicId)` | `FolderResultDto(Folder, Version)` |
| `CreateFolderUseCase` (FD-04) | `CreateFolderCommand(Mount, ParentFolderPublicId?, Name)` | `FolderResultDto` |
| `UpdateFolderUseCase` (FD-05) | `UpdateFolderCommand(Mount, FolderPublicId, ExpectedVersion, FolderNameChange?, FolderParentChange?)` | `FolderResultDto` |

`Mount`는 `AuthorizedMountContext`다. `Items`는 폴더·파일 항목 DTO의 합 타입이다. 변경 값 객체를 생략하면 해당 값을 유지하고, `FolderParentChange.Value`가 null이면 최상위로 옮긴다. 포트 이름은 구현 시 조정할 수 있지만 책임은 다음과 같이 나눈다. 잠금과 쓰기 포트를 트랜잭션 밖에서 호출하면 programmer error로 처리한다.

| 포트 | 책임 |
|---|---|
| `IContentTreeLock` | 현재 트랜잭션에서 Mount 행을 공유 또는 배타로 잠그고, 잠근 Mount의 Space와 상태를 반환한다. |
| `IFolderReader` | Mount 내부 ID와 폴더 PublicId로 `Folder`와 부모 PublicId를 담은 독립 snapshot을 반환한다. 범위 밖이면 null이다. |
| `IFolderAncestryReader` | 폴더부터 최상위까지 조상 사슬의 내부 ID·PublicId·상태를 반환한다. 조상 상태 확인과 순환 검사에 쓴다. |
| `IContentNameConflictReader` | 위치·비교 이름·제외할 항목을 받아 3번 규칙의 충돌 여부를 반환한다. |
| `IFolderWriter` | 새 폴더의 두 행을 등록하거나, 관찰한 버전을 원본 값으로 변경을 등록한다. 저장과 커밋은 UseCase가 맡는다. |
| `IContentChildrenReader` | 한 위치의 항목을 그룹·정렬·cursor 기준으로 한 페이지 조회한다. |

기존 `ISpaceAuthorizationReader`, `IUnitOfWork`, `ITransactionExecutor`, `IClock`을 재사용한다. [Repository 공통 계약](../repositories/persistence-repositories.md)

## 선행 변경

- **오류 코드.** `FOLDER_NAME_CONFLICT`, `MOUNT_ARCHIVED`와 저장소 변환용 내부 코드 `CONTENT_NAME_CONFLICT`를 추가한다. UnitOfWork는 `ux_entries_parent_name_live` 위반을 `CONTENT_NAME_CONFLICT`로 바꾸고, Folder 유즈케이스는 이를 `FOLDER_NAME_CONFLICT`로, File 유즈케이스는 `FILE_NAME_CONFLICT`로 바꾼다. HTTP 카탈로그에는 `FOLDER_NAME_CONFLICT`·`FOLDER_CYCLE`·`FOLDER_INVALID_STATUS`·`MOUNT_ARCHIVED`를 409로 등록한다. 등록하지 않은 코드는 500이 된다. [오류 카탈로그](../../src/CloudSharp.Api/Contracts/Mapping/ErrorHttpStatusCodeCatalog.cs) · [저장 오류 변환](../../src/CloudSharp.Infrastructure/Persistence/Transactions/README.md#저장-오류-변환)
- **보관된 Mount.** 현재 Mount 필터는 허용하지 않는 Mount 상태를 모두 409 `REQUEST_CONFLICT`로 반환한다. 상태 거부 오류에 실제 Mount 상태를 보존하고, 콘텐츠 endpoint에서만 `ARCHIVED`를 409 `MOUNT_ARCHIVED`로 변환한다. Mount 관리 endpoint의 기존 응답은 유지한다. [Mount API 설계](../../.llm/api/mounts.md#space와-콘텐츠-api-연결)
- **도메인 행위.** FD-05에서 `Rename`과 `MoveTo`를 차례로 호출하면 버전이 2 오르고, 두 번째 행위가 실패하면 첫 변경이 객체에 남는다. 커밋되지는 않지만 `Mount.UpdateSettings`처럼 이름과 부모를 함께 검증하고 버전을 한 번만 올리는 행위를 `Folder`에 추가한다.
- **스키마.** `directory_entries`·`folders`의 EF 엔티티와 migration을 먼저 만든다. 목록 인덱스 `idx_entries_mount_parent_live`의 조건을 `ACTIVE`에서 이름 유일성 인덱스와 같은 `ACTIVE`·`TRASHING`으로 맞춘다. `UPDATED_AT`·`SIZE` 정렬용 인덱스는 Repository 설계에서 정한다.

## 추가로 정할 항목

- **상위 문서의 Space 경로.** [기획서](../../.llm/%EB%B0%B1%EC%97%94%EB%93%9C%20%ED%94%84%EB%A1%9C%EB%8D%95%EC%85%98%20%EC%8B%A0%EA%B7%9C%20%EA%B5%AC%EC%B6%95%20%EA%B8%B0%ED%9A%8D%EC%84%9C.md)의 v1→v2 대응표와 `contracts/permissions`의 콘텐츠 표는 Mount 도입 전의 `S/folders/...` 경로와 Space 권한을 쓴다. 이 문서는 `.llm/api/content-transfer.md`의 `M/...` 경로와 Mount 유효 권한을 따르므로 두 문서를 갱신해야 한다. `.llm/pipeline/trash.md`도 폴더 휴지통을 MVP에서 제외하지만, TrashOperation 설계는 트리 휴지통을 포함한다.
- **휴지통 API의 Mount 권한.** `S/trash-operations`와 `S/trash`는 Space의 `FILES_*`로 정의되어 Mount 덮어쓰기를 반영하지 못한다. 대상이 속한 Mount의 유효 권한으로 평가하거나 경로를 `M` 아래로 옮겨야 한다. 또 트리 복원에는 중간 상태가 없어 복원 처리 중 하위 위치의 쓰기와 충돌할 수 있다. 두 문제는 Trash 유즈케이스 설계에서 정한다.
- **이름 정규화.** 비교 이름에는 Unicode 정규화를 적용하지 않는다. macOS에서 온 NFD 이름과 NFC 이름은 같은 글자여도 함께 존재할 수 있다. NFC 정규화 여부를 도메인과 업로드 예약에 함께 정한다.
- **breadcrumb.** 전체 경로를 저장하지 않으므로 FD-02만으로 상위 경로를 그리려면 깊이만큼 요청해야 한다. FD-02 응답에 최상위부터 부모까지의 `ancestors`(PublicId·이름)를 추가하고 조상 사슬 조회를 재사용하는 확장을 제안한다.
- **깊이 상한.** 상한이 없으면 쓰기마다 수행하는 조상 사슬 검사의 비용이 깊이에 비례한다. 상한을 둘지와 그 값을 정한다.

## 검증 기준

- **이름.** 대소문자만 다른 이름과 파일·폴더 교차 충돌, 최상위와 하위의 별도 이름 공간, `TRASHING`의 이름 점유와 `TRASHED`의 이름 해제, 만료 전 예약과의 충돌, 대소문자만 바꾸는 자기 이름 변경을 검증한다.
- **트리.** 자신이나 하위로의 이동은 `FOLDER_CYCLE`, 다른 Mount의 폴더나 파일 PublicId를 부모로 지정하면 404, `TRASHING` 조상 아래의 생성·변경은 409다. 서로를 향한 동시 이동(A→B, B→A)은 하나만 성공해야 한다. 휴지통 요청과 경합한 생성·이동 뒤에도 휴지통 트리 아래에 `ACTIVE` 항목이 남지 않아야 한다.
- **인가.** `VIEWER`의 생성·변경과 `FILES_READ`를 거부한 덮어쓰기에서의 목록 조회는 404다. 보관된 Mount·Space에서는 조회가 성공하고 쓰기는 409다. Mount 보관과 경합한 생성은 보관 전이나 후 중 한쪽으로 직렬화된다.
- **동시성·멱등성.** 같은 이름을 동시에 만들면 하나만 201이고 나머지는 409다. 오래된 `If-Match`는 412다. 같은 키·입력의 재시도는 최초 201 본문·`Location`·ETag를 재생하고, 롤백된 요청은 멱등 기록을 남기지 않는다.
- **목록.** 폴더 그룹 우선, 정렬·방향·PublicId tie-breaker, `SIZE` 정렬의 폴더 이름순, 다른 폴더·`type`·`sort`에 재사용한 cursor의 400, 페이지 사이 권한 변경 반영, `TRASHING` 항목 표시와 `TRASHED` 항목 비표시를 확인한다. [기존 Folder 도메인 테스트](../../tests/CloudSharp.Core.Tests/Domain/Folders/FolderTests.cs)
