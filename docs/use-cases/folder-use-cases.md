# Folder 유즈케이스

CloudSharp Production v1에서 Mount 안의 논리 폴더를 조회·생성하고 이름을 바꾸거나 옮기는 유즈케이스를 다룬다. 폴더 안의 항목 목록과 검색은 [Content 유즈케이스](content-use-cases.md)가 맡는다. 휴지통 이동·복원·영구 삭제는 [Trash 유즈케이스](trash-use-cases.md)의 TrashOperation이 맡으며, 이 문서는 그 경계만 정한다. [Folder 도메인 설계](../../.llm/domains/folder.md) · [콘텐츠 API 설계](../../.llm/api/content-transfer.md#2-folder) · [콘텐츠 테이블](../../.llm/database/content.md) · [Folder 도메인 코드](../../src/CloudSharp.Core/Domain/Folders/Folder.cs) · [Mount 유즈케이스](mount-use-cases.md)

현재 Core에는 `Folder`·`DirectoryEntry`와 FD-02·FD-04·FD-05의 유즈케이스·포트·테스트가 있으며, 생성·이동의 깊이 확인과 응답의 `ancestors`도 들어 있다. 저장소·endpoint는 아직 없으며, 아래 계약을 구현 기준으로 삼는다.

## 공통 규칙

- `S`는 `/api/v2/spaces/{spacePublicId}`, `M`은 `S/mounts/{mountPublicId}`, `F`는 `M/folders/{folderPublicId}`다. 행위자는 활성 계정의 Session 사용자다. 설계상 MCP(`files:read`·`files:write`)도 허용 대상이지만 연결은 후속 작업이다.
- **인가.** 모든 경로는 `MountAuthorizationFilter`로 Mount 유효 권한을 확인하고, 유즈케이스는 `AuthorizedMountContext`를 받는다. 조회에는 `FILES_READ`, 변경에는 `FILES_WRITE`가 필요하다. 콘텐츠 경로는 권한 부족을 미존재와 같은 `404 RESOURCE_NOT_FOUND`로 마스킹한다(`maskPermissionDenied: true`). 조회는 Space와 Mount가 `ACTIVE`·`ARCHIVED`일 때, 변경은 둘 다 `ACTIVE`일 때 허용한다. [콘텐츠 권한 계약](../../contracts/permissions/README.md#콘텐츠전송-endpoint) · [Mount 유효 권한](../security/permissions.md#mount-유효-권한-계산)
- **폴더별 ACL 없음.** 같은 Mount의 폴더는 모두 Mount 유효 권한을 공유한다. 쓰기 버튼 표시처럼 화면에 필요한 권한은 Mount 상세의 `myAccess`로 판단한다. 유즈케이스는 권한을 다시 검사하지 않는다.
- **소속.** 폴더 PublicId는 경로의 Mount 안에서만 해석한다. 다른 Mount·Space의 폴더나 파일의 PublicId를 경로나 본문(`parentFolderPublicId`)에 넣으면 미존재와 같은 404다. 따라서 다른 Mount로는 이동할 수 없다.
- **이름.** trim 후 1~255자이며 `.`, `..`, `/ \ < > : " | ? *`, 제어 문자는 쓸 수 없다. 비교 이름은 trim한 이름의 `ToUpperInvariant` 결과다. Mount 최상위와 각 폴더 아래는 각각 하나의 이름 공간이며 파일과 폴더가 함께 쓴다. [이름 규칙 코드](../../src/CloudSharp.Core/Domain/DirectoryEntries/DirectoryEntry.cs)
- **깊이.** Mount 최상위 폴더를 1단계로 세며 폴더는 100단계까지 둘 수 있다. 100단계 폴더에는 파일만 둘 수 있고, 하위 폴더를 만들거나 옮겨 올 수 없다. 파일은 단계에 세지 않는다. 휴지통에 있는 하위 폴더도 깊이에 넣으므로, 원래 위치로 복원할 때는 깊이 때문에 실패하지 않는다. 다만 `PURGING`·`PURGED` 폴더와 그 아래는 넣지 않는다. 영구 삭제는 되돌릴 수 없고 `PURGING` 조상 아래의 항목은 복원 요청이 409로 막혀, 다시 활성화되지 않기 때문이다. [깊이 정책 코드](../../src/CloudSharp.Core/UseCases/Folders/FolderDepthPolicy.cs)
  - 경로 길이가 아니라 단계 수로 제한한다. 경로를 저장하지 않으므로, 경로 길이를 제한하면 상위 폴더 이름을 바꿀 때마다 하위 트리 전체를 검사해야 하기 때문이다. 상한이 있으면 쓰기마다 하는 조상 사슬 검사와 재귀 조회의 비용에도 상한이 생긴다. 값은 Google Drive 내 드라이브와 같다.
- **수명 주기.** 폴더 자신의 상태에 따라 아래 표처럼 처리한다. 쓰기에는 대상 폴더와 목적지 폴더뿐 아니라 그 조상도 모두 `ACTIVE`여야 한다. 그래서 휴지통·복원 처리 중인 조상 아래에서는 생성·변경이 막힌다.

| 폴더 상태 | 상세(FD-02) | 부모 위치의 목록 | 하위 목록(CT-02) | 변경(FD-05)·부모로 지정 |
|---|---|---|---|---|
| `ACTIVE` | 200 | 표시 | 200 | 조상이 모두 `ACTIVE`이면 허용, 아니면 409 |
| `TRASHING` | 200 | `lifecycleStatus`와 함께 표시 | 409 | 409 |
| `TRASHED` | 200 | 표시하지 않음(휴지통 목록에서 조회) | 409 | 409 |
| `RESTORING` | 200 | `lifecycleStatus`와 함께 표시 | 409 | 409 |
| `PURGING`·`PURGED` | 404 | 표시하지 않음 | 404 | 404 |

표의 409는 모두 `FOLDER_INVALID_STATUS`다. 목록과 검색의 표시 규칙은 [Content 유즈케이스](content-use-cases.md#공통-규칙)를 따른다.

## 유즈케이스 목록

| ID | 유즈케이스 | 사용 주체 | API | 행위자·조건 | 성공 결과 |
|---|---|---|---|---|---|
| FD-02 | 폴더 상세 조회 | API | `GET F` | `FILES_READ` | 200, 폴더 상세와 ETag |
| FD-04 | 폴더 생성 | API | `POST M/folders` | `FILES_WRITE`, 활성 Space·Mount, `Idempotency-Key` | 201, 폴더 상세, `Location: F`, `ETag: "v1"` |
| FD-05 | 폴더 이름 변경·이동 | API | `PATCH F` | `FILES_WRITE`, 활성 Space·Mount, 폴더 `If-Match` | 200, 변경된 상세와 ETag |

Mount 최상위·폴더 하위 항목 목록(이전 FD-01·FD-03)은 [Content 유즈케이스](content-use-cases.md)의 CT-01·CT-02로 옮겼다.

폴더 `DELETE`는 두지 않는다. 휴지통 이동·복원·영구 삭제는 `M/trash-operations`가 비동기로 처리한다. [Trash 유즈케이스](trash-use-cases.md)

## 조회

- **FD-02 상세.** `folderPublicId`, `spacePublicId`, `mountPublicId`, `parentFolderPublicId`(최상위는 null), `ancestors`, `name`, `lifecycleStatus`, `createdAt`, `updatedAt`을 반환한다. ETag는 함께 읽은 폴더 버전으로 만든다. 하위 항목이 추가·삭제되어도 폴더 버전은 바뀌지 않는다. 따라서 다른 사용자의 업로드 때문에 이름 변경이 412로 실패하지 않는다. FD-04·FD-05의 응답도 같은 형식이다.
- **위치(`ancestors`).** 최상위 폴더부터 부모 폴더까지를 차례로 담은 `{folderPublicId, name}` 배열이며, 화면은 이것으로 breadcrumb를 그린다. Mount 최상위 폴더는 빈 배열이고, 깊이 상한 때문에 길이는 99를 넘지 않는다. 파일 상세(FL-01)와 검색 항목(CT-03·04)도 같은 규칙을 쓴다.
  - FD-02는 부모가 있을 때 부모의 조상 사슬을 한 번 더 읽는다. FD-04·FD-05는 쓰기 전에 확인한 부모·목적지·현재 위치의 사슬을 그대로 쓰므로 조회가 늘지 않는다.
  - 상위 폴더의 이름이나 위치가 바뀌어도 이 폴더의 버전은 그대로다. 그래서 폴더 ETag는 `If-Match`에만 쓰고 `If-None-Match` 조건부 조회에는 쓰지 않는다.
  - FD-02는 폴더와 조상 사슬을 트랜잭션 없이 따로 읽으므로 그 사이의 이동이 섞일 수 있다. FD-04의 멱등 재생은 최초 응답을 그대로 돌려주므로, 그 뒤에 바뀐 상위 폴더 이름은 반영하지 않는다.
- 조회에는 트랜잭션과 잠금을 쓰지 않는다.

## 변경 흐름과 트랜잭션

1. **Mount 트리 잠금.** 콘텐츠 쓰기는 트랜잭션 첫 단계에서 대상 Mount 행을 잠그고, 잠근 행으로 Mount의 Space 소속과 `ACTIVE` 상태를 다시 확인한다. 폴더 생성, 이름만 바꾸는 FD-05, 파일 생성·이름 변경·이동, 업로드 예약은 공유 잠금(`FOR SHARE`)을 쓴다. 파일은 하위 항목이 없으므로 이동도 공유 잠금이면 된다. 부모를 보낸 FD-05와 폴더 대상 TrashOperation 요청(TRASH·RESTORE·PURGE)은 배타 잠금(`FOR NO KEY UPDATE`)을 쓴다.
   - 이 잠금으로 조상 사슬 검사와 순환 검사가 같은 Mount의 폴더 이동·휴지통 요청과 겹치지 않는다. Mount 보관·설정 변경과도 직렬화되므로 보관 뒤에 커밋되는 쓰기가 없다. Mount 행이 쓰기 경합 지점이 되지만 v1 단일 서버 규모에서는 허용한다.
   - 휴지통 Worker의 하위 항목 batch와 조회는 잠그지 않는다. Space 행은 업로드 용량 예약이 자주 갱신하므로 잠그지 않고, 같은 트랜잭션에서 상태만 다시 읽는다(Mount 유즈케이스와 같은 방식). 그래서 Space 보관과 겹친 진행 중 쓰기는 보관 직후 커밋될 수 있다. [기존 Mount 변경 흐름](../../src/CloudSharp.Core/UseCases/Mounts/MountMutationWorkflow.cs)
2. **위치 확인.** 부모를 지정하면 같은 Mount에서 폴더를 찾는다. 없거나, 파일이거나, `PURGING`·`PURGED`이면 404다. 부모와 그 조상이 모두 `ACTIVE`가 아니면 409 `FOLDER_INVALID_STATUS`다. 부모를 생략하거나 null로 보내면 Mount 최상위다.
   - **깊이.** 부모의 단계는 조상 확인에서 읽은 사슬의 길이이며, 부모가 없으면(Mount 최상위) 0이다. 생성은 부모 단계에 1을 더한 값이 100을 넘으면 409 `FOLDER_DEPTH_EXCEEDED`다. 이미 읽은 사슬을 쓰므로 조회가 늘지 않는다.
   - 부모를 바꾸는 FD-05는 목적지 단계와 옮기는 폴더의 높이를 더한 값이 100을 넘으면 같은 오류다. 높이는 옮기는 폴더 자신을 1로 세어 가장 깊은 하위 폴더까지의 단계 수이며, 휴지통에 있는 하위 폴더도 센다. `PURGING`·`PURGED` 폴더와 그 아래는 세지 않는다. 하위 폴더만 재귀로 내려가고, 허용 높이를 넘는지만 확인하므로 그 깊이까지만 읽는다. 배타 잠금 안에서 읽으므로 같은 Mount의 생성·이동과 겹치지 않는다.
3. **이름 충돌.** 목적지 위치에 비교 이름이 같은 (a) `ACTIVE`·`TRASHING`·`RESTORING` 파일·폴더나 (b) 만료 전 `ACTIVE` 업로드 예약이 있으면 409 `FOLDER_NAME_CONFLICT`다. 자기 자신은 제외하므로 대소문자만 바꾸는 이름 변경은 성공한다. `TRASHED` 항목은 이름을 점유하지 않는다.
   - (a)는 DB 부분 유일 인덱스 `ux_entries_parent_name_live`가 최종 판정하며, 저장 시 위반도 같은 오류로 변환한다.
   - (b)는 사전 확인이다. 동시에 생성된 예약과의 충돌은 Upload finalize가 처리한다. (b) 확인은 Upload 구현과 함께 연결한다. [예약 유일성](../../.llm/domains/file-reservation.md#동시성트랜잭션)
4. **FD-04 생성.** 본문은 `name`과 선택 필드 `parentFolderPublicId`다. 공유 잠금, Space·Mount 재확인, 위치·깊이 확인, 이름 충돌 확인 순서로 진행한다. `Folder.Create`에 Space·Mount·부모의 내부 ID, 요청자 사용자 ID, 이름, `IClock.UtcNow`를 넘겨 `ACTIVE`, 버전 1의 폴더를 만든다. `directory_entries`·`folders` 행과 멱등 완료 기록을 한 트랜잭션에 커밋한다.
   - `Idempotency-Key`는 요청자·메서드·`M/folders` 경로에 묶고, 지문은 미디어 타입·부모(생략은 null)·이름으로 만든다. Mount 필터가 멱등 필터보다 먼저 실행되므로 재생에도 최신 쓰기 자격이 필요하다.
   - 같은 입력의 완료 요청은 최초 201 본문·`Location`·ETag를 재생한다. 다른 입력은 409 `IDEMPOTENCY_KEY_REUSED`, 처리 중인 동일 요청은 409 `IDEMPOTENCY_REQUEST_IN_PROGRESS`다. [멱등 키 구현](../../src/CloudSharp.Api/README.md#idempotency-key)
5. **FD-05 변경.** 본문은 `name`, `parentFolderPublicId` 중 하나 이상을 받으며 `name: null`은 400이다. `parentFolderPublicId`를 생략하면 현재 위치를 유지하고, null이면 Mount 최상위로, PublicId면 같은 Mount의 해당 폴더로 옮긴다. API는 생략과 null을 구분해 바인딩한다(`UpdateMountRequest`와 같은 방식).
   - 처리 순서는 잠금(부모를 보냈으면 배타) → Space·Mount 재확인 → 대상 폴더 조회(404) → `If-Match` 대조(412) → 대상과 조상의 `ACTIVE` 확인(409) → 부모를 보냈으면 목적지 확인, 순환 검사, 깊이 확인 → 이름 충돌 확인이다.
   - 목적지가 자신이거나 자신의 하위 폴더면 409 `FOLDER_CYCLE`이다. 하위 항목은 부모 참조를 그대로 유지하므로 폴더 행 하나만 바뀌고 물리 저장소는 움직이지 않는다.
6. **저장과 응답.** 실제로 바뀐 경우에만 버전과 `updatedAt`을 올리고, 조회 때 관찰한 버전을 낙관적 동시성 원본 값으로 저장한다. 이름과 위치가 같은 요청은 저장하지 않고 현재 ETag와 함께 200을 반환한다. 클라이언트는 ETag의 증가 폭에 의존하지 않는다. 도메인 설계의 `FolderCreated`·`FolderRenamed`·`FolderMoved` 이벤트는 Outbox를 구현한 뒤 같은 트랜잭션에 기록한다.

## 오류 계약

| 상황 | API 결과 |
|---|---|
| 잘못된 UUID·필드, 빈 PATCH, `name: null`, 이름 규칙 위반, 잘못된 `If-Match` 형식 | 400 `REQUEST_VALIDATION_FAILED`(이름 오류는 `name`/`CONTENT_NAME_INVALID`) |
| Session 인증 실패 | 401 공통 인증 오류 |
| Space·Mount·폴더 미존재, 다른 Mount·Space의 폴더, 폴더 자리의 파일 PublicId, `MOUNT_VIEW`·`FILES_READ`·`FILES_WRITE` 부족, `PURGING`·`PURGED` 폴더 | 404 `RESOURCE_NOT_FOUND` |
| 대상·목적지 폴더나 그 조상이 `ACTIVE`가 아님 | 409 `FOLDER_INVALID_STATUS` |
| 자신이나 하위 폴더로 이동 | 409 `FOLDER_CYCLE` |
| 생성·이동하면 폴더가 100단계를 넘음 | 409 `FOLDER_DEPTH_EXCEEDED` |
| 목적지에 비교 이름이 같은 파일·폴더·업로드 예약이 있음 | 409 `FOLDER_NAME_CONFLICT` |
| 보관된 Space·Mount에 쓰기 | 409 `SPACE_ARCHIVED`·`MOUNT_ARCHIVED` |
| 멱등 키를 다른 입력에 재사용했거나 동일 요청이 처리 중 | 409 `IDEMPOTENCY_KEY_REUSED`·`IDEMPOTENCY_REQUEST_IN_PROGRESS` |
| 폴더 ETag 불일치 또는 저장 시 버전 충돌 | 412 `PRECONDITION_FAILED` |
| FD-05의 `If-Match` 누락 | 428 `PRECONDITION_REQUIRED` |
| PostgreSQL 가용성 장애 | 503 `DEPENDENCY_UNAVAILABLE` |

필터는 Space 접근 자격, Space 상태, Mount 소속, `MOUNT_VIEW`, Mount 상태, 요구 권한 순서로 확인한다. 그래서 `FILES_WRITE`가 없는 사용자도 보관된 Space나 Mount에 쓰기를 요청하면 409를 받는다. `MOUNT_VIEW`가 없으면 Mount 상태와 관계없이 404다. 도메인의 시각·버전 불변 조건 위반(`CONTENT_INVALID_STATE`)은 409 `REQUEST_CONFLICT`로 변환한다. [Mount 인가 정책](../../src/CloudSharp.Core/Policies/Authorization/MountAuthorizationPolicy.cs)

## 휴지통·업로드와의 경계

- **휴지통.** 휴지통 이동·복원·영구 삭제는 [Trash 유즈케이스](trash-use-cases.md)가 맡으며, 폴더 대상 요청은 세 유형 모두 배타 잠금 안에서 처리한다. TRASH 요청은 대상과 조상이 `ACTIVE`인지 확인하고 `BeginTrash`로 루트를 즉시 `TRASHING`으로 바꾼다. Worker는 하위 항목을 batch로 처리하고, 루트의 `MarkTrashed`는 하위 처리가 끝난 뒤에 해야 그동안 하위 변경이 막힌다. RESTORE는 목적지를 생략하면 원래 부모로, null이면 Mount 최상위로 복원한다. 요청에서 이 문서의 위치 확인·순환 검사·깊이·이름 충돌 규칙을 그대로 쓰며, 실패하면 이름이나 위치를 자동으로 바꾸지 않고 409로 거절한다(이름 충돌은 `TRASH_RESTORE_NAME_CONFLICT`, 깊이 초과는 `FOLDER_DEPTH_EXCEEDED`). 통과하면 `BeginRestore`로 루트를 목적지로 옮겨 `RESTORING`으로 바꾸고, Worker가 하위를 복원한 뒤 `MarkRestored`로 `ACTIVE`로 바꾼다. PURGE는 `TRASHED → PURGING → PURGED` 순서로 진행하고, 폴더 행은 보존 기간이 지난 뒤 하위부터 hard delete한다. [TrashOperation 도메인](../../.llm/domains/trash-operation.md)
- **업로드.** Upload 생성과 finalize는 공유 잠금 안에서 대상 폴더와 조상이 `ACTIVE`인지 확인한다. 업로드 중 대상 폴더가 휴지통으로 가면 finalize가 실패해야 하며, 휴지통 트리 아래에 `ACTIVE` 파일을 만들지 않는다. 예약의 비교 이름은 폴더와 같은 정규화를 쓴다.
- **루트와 Space.** Mount가 트리의 루트이며 루트 폴더 행은 없다. Mount는 휴지통 대상이 아니므로 루트 삭제는 구조적으로 불가능하다. 같은 Space 보장은 Mount 범위의 PublicId 해석과 `(mount_id, space_id)`·`(parent_folder_id, mount_id)` 복합 FK가 맡는다. 이로써 기획서 PFR-006(동일 Space 보장, 순환 이동·루트 삭제 차단)을 충족한다.

## Core 구현 계약

| 유즈케이스 | 입력 | 결과 |
|---|---|---|
| `GetFolderUseCase` (FD-02) | `GetFolderQuery(Mount, FolderPublicId)` | `FolderResultDto(Folder, Version)` |
| `CreateFolderUseCase` (FD-04) | `CreateFolderCommand(Mount, ParentFolderPublicId?, Name)` | `FolderResultDto` |
| `UpdateFolderUseCase` (FD-05) | `UpdateFolderCommand(Mount, FolderPublicId, ExpectedVersion, FolderNameChange?, FolderParentChange?)` | `FolderResultDto` |

`Mount`는 `AuthorizedMountContext`다. `FolderDto`는 `Ancestors`(최상위부터 부모까지의 `ContentAncestorDto(FolderPublicId, Name)` 목록)를 담는다. 목록 유즈케이스의 계약은 [Content 유즈케이스](content-use-cases.md#core-구현-계약)에 있다. 변경 값 객체를 생략하면 해당 값을 유지하고, `FolderParentChange.Value`가 null이면 최상위로 옮긴다. 포트 이름은 구현 시 조정할 수 있지만 책임은 다음과 같이 나눈다. 잠금과 쓰기 포트를 트랜잭션 밖에서 호출하면 programmer error로 처리한다.

| 포트 | 책임 |
|---|---|
| `IContentTreeLock` | 현재 트랜잭션에서 Mount 행을 공유 또는 배타로 잠그고, 잠근 Mount의 Space와 상태를 반환한다. |
| `IFolderReader` | Mount 내부 ID와 폴더 PublicId로 `Folder`와 부모 PublicId를 담은 독립 snapshot을 반환한다. 범위 밖이면 null이다. |
| `IFolderAncestryReader` | 폴더부터 최상위까지 조상 사슬의 내부 ID·PublicId·이름·상태를 반환한다. 조상 상태 확인, 순환 검사, 깊이 확인, `ancestors`에 쓴다. 검색 페이지를 위해 Space 안 여러 폴더의 사슬을 한 번에 읽는 일괄 조회도 두며, 겹치는 조상은 한 번만 읽는다. |
| `IFolderHeightReader` | 폴더와 그 하위 폴더(`PURGING`·`PURGED` 폴더와 그 아래 제외)의 높이가 주어진 값을 넘는지 반환한다. 그 깊이까지만 내려간다. 부모를 바꾸는 이동과 복원에 쓴다. |
| `IContentNameConflictReader` | 위치·비교 이름·제외할 항목을 받아 3번 규칙의 충돌 여부를 반환한다. |
| `IFolderWriter` | 새 폴더의 두 행을 등록하거나, 관찰한 버전을 원본 값으로 변경을 등록한다. 저장과 커밋은 UseCase가 맡는다. |

기존 `ISpaceAuthorizationReader`, `IUnitOfWork`, `ITransactionExecutor`, `IClock`을 재사용한다. 각 포트의 PostgreSQL 저장소 계약은 [Folder Repository](../repositories/folder-repositories.md)에 있다. [Repository 공통 계약](../repositories/persistence-repositories.md)

## 선행 변경

- **오류 코드.** `FOLDER_NAME_CONFLICT`, `MOUNT_ARCHIVED`와 저장소 변환용 내부 코드 `CONTENT_NAME_CONFLICT`를 추가한다. UnitOfWork는 `ux_entries_parent_name_live` 위반을 `CONTENT_NAME_CONFLICT`로 바꾸고, Folder 유즈케이스는 이를 `FOLDER_NAME_CONFLICT`로, File 유즈케이스는 `FILE_NAME_CONFLICT`로 바꾼다. HTTP 카탈로그에는 `FOLDER_NAME_CONFLICT`·`FOLDER_CYCLE`·`FOLDER_INVALID_STATUS`·`MOUNT_ARCHIVED`를 409로 등록한다. 등록하지 않은 코드는 500이 된다. [오류 카탈로그](../../src/CloudSharp.Api/Contracts/Mapping/ErrorHttpStatusCodeCatalog.cs) · [저장 오류 변환](../../src/CloudSharp.Infrastructure/Persistence/Transactions/README.md#저장-오류-변환)
- **보관된 Mount.** 현재 Mount 필터는 허용하지 않는 Mount 상태를 모두 409 `REQUEST_CONFLICT`로 반환한다. 상태 거부 오류에 실제 Mount 상태를 보존하고, 콘텐츠 endpoint에서만 `ARCHIVED`를 409 `MOUNT_ARCHIVED`로 변환한다. Mount 관리 endpoint의 기존 응답은 유지한다. [Mount API 설계](../../.llm/api/mounts.md#space와-콘텐츠-api-연결)
- **도메인 행위.** FD-05에서 `Rename`과 `MoveTo`를 차례로 호출하면 버전이 2 오르고, 두 번째 행위가 실패하면 첫 변경이 객체에 남는다. 커밋되지는 않지만 `Mount.UpdateSettings`처럼 이름과 부모를 함께 검증하고 버전을 한 번만 올리는 행위를 `Folder`에 추가한다.
- **스키마.** `directory_entries`·`folders`의 EF 엔티티를 먼저 만든다. 목록 인덱스의 조건과 정렬·검색용 인덱스는 [Content 유즈케이스](content-use-cases.md#선행-변경)에서 다룬다.
- **깊이 상한.** Core에는 상한 정책, 오류 코드 `FOLDER_DEPTH_EXCEEDED`, 생성·이동의 깊이 확인, 높이 조회 포트를 추가했다. 남은 일은 `IFolderHeightReader`의 PostgreSQL 구현과, 위의 다른 Folder 오류 코드와 함께 `FOLDER_DEPTH_EXCEEDED`를 HTTP 카탈로그에 409로 등록하는 것이다. TrashOperation의 복원도 같은 정책과 포트로 확인한다. `.llm`의 Folder 도메인과 콘텐츠 API 설계에는 반영했다.
- **상위 문서(반영함).** [기획서](../../.llm/%EB%B0%B1%EC%97%94%EB%93%9C%20%ED%94%84%EB%A1%9C%EB%8D%95%EC%85%98%20%EC%8B%A0%EA%B7%9C%20%EA%B5%AC%EC%B6%95%20%EA%B8%B0%ED%9A%8D%EC%84%9C.md#103-기존-endpoint-판정)의 v1→v2 대응표를 `M/...` 경로와 TrashOperation 통합으로 고쳤다. [휴지통 파이프라인](../../.llm/pipeline/trash.md)은 폴더 트리를 포함한 TrashOperation 흐름으로 다시 썼다. 권한 계약의 콘텐츠 표는 이미 `M` 경로와 Mount 유효 권한을 쓴다.
- **위치(`ancestors`).** Core에는 `FolderAncestor`의 이름, `ContentAncestorDto`, `FolderDto`·`FileDto`의 `Ancestors`를 추가했다. `GetFolderUseCase`·`GetFileUseCase`는 부모의 조상 사슬을 한 번 읽고, 생성·변경 유즈케이스는 이미 읽은 사슬로 채운다. 남은 일은 `IFolderAncestryReader`의 PostgreSQL 구현이 이름도 함께 읽게 하는 것과, 검색을 구현할 때 일괄 조회를 추가하는 것이다. `.llm`의 콘텐츠 API 설계에는 반영했다.

## 추가로 정할 항목

- **이름 정규화.** 비교 이름에는 Unicode 정규화를 적용하지 않는다. macOS에서 온 NFD 이름과 NFC 이름은 같은 글자여도 함께 존재할 수 있다. NFC 정규화 여부를 도메인과 업로드 예약에 함께 정한다.

## 검증 기준

- **이름.** 대소문자만 다른 이름과 파일·폴더 교차 충돌, 최상위와 하위의 별도 이름 공간, `TRASHING`·`RESTORING`의 이름 점유와 `TRASHED`의 이름 해제, 만료 전 예약과의 충돌, 대소문자만 바꾸는 자기 이름 변경을 검증한다.
- **트리.** 자신이나 하위로의 이동은 `FOLDER_CYCLE`, 다른 Mount의 폴더나 파일 PublicId를 부모로 지정하면 404, `TRASHING` 조상 아래의 생성·변경은 409다. 서로를 향한 동시 이동(A→B, B→A)은 하나만 성공해야 한다. 휴지통 요청과 경합한 생성·이동 뒤에도 휴지통 트리 아래에 `ACTIVE` 항목이 남지 않아야 한다.
- **깊이.** 99단계 폴더 아래 생성은 성공하고 100단계 폴더 아래 폴더 생성은 409 `FOLDER_DEPTH_EXCEEDED`다. 100단계 폴더에도 파일은 둘 수 있다. 옮긴 뒤 가장 깊은 하위 폴더가 100단계를 넘는 이동·복원은 거부하며, 휴지통에 있는 하위 폴더도 높이에 넣고, `PURGING` 폴더 아래의 폴더는 넣지 않는다. Mount 최상위로 옮길 때와 원래 위치로 복원할 때는 깊이 때문에 실패하지 않는다.
- **위치.** FD-02·FD-04·FD-05의 `ancestors`가 최상위부터 부모까지의 순서인지, 최상위 폴더는 빈 배열인지, 이동 뒤에는 새 위치의 사슬인지 확인한다. 상위 폴더 이름이 바뀌어도 폴더 ETag는 그대로다.
- **인가.** `VIEWER`의 생성·변경과 `FILES_READ`를 거부한 덮어쓰기에서의 상세 조회는 404다. 보관된 Mount·Space에서는 조회가 성공하고 쓰기는 409다. Mount 보관과 경합한 생성은 보관 전이나 후 중 한쪽으로 직렬화된다.
- **동시성·멱등성.** 같은 이름을 동시에 만들면 하나만 201이고 나머지는 409다. 오래된 `If-Match`는 412다. 같은 키·입력의 재시도는 최초 201 본문·`Location`·ETag를 재생하고, 롤백된 요청은 멱등 기록을 남기지 않는다. [기존 Folder 도메인 테스트](../../tests/CloudSharp.Core.Tests/Domain/Folders/FolderTests.cs)

목록의 검증 기준은 [Content 유즈케이스](content-use-cases.md#검증-기준)에 있다.
