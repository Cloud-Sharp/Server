# Content 유즈케이스

CloudSharp Production v1에서 Mount 안의 파일과 폴더를 함께 조회하는 유즈케이스를 다룬다. 한 위치의 항목 목록과, Mount 하나 또는 Space 전체를 범위로 하는 파일·폴더 검색이 대상이다. 항목 하나의 상세·생성·변경은 [Folder 유즈케이스](folder-use-cases.md)와 [File 유즈케이스](file-use-cases.md)가 맡는다. [콘텐츠 목록 API](../../.llm/api/content-transfer.md#3-콘텐츠-목록) · [검색 API](../../.llm/api/content-transfer.md#5-검색) · [콘텐츠 테이블](../../.llm/database/content.md) · [콘텐츠 권한 계약](../../contracts/permissions/README.md#콘텐츠전송-endpoint) · [Mount 유즈케이스](mount-use-cases.md)

목록 규칙은 Folder 유즈케이스의 FD-01·FD-03을 옮긴 것이다. CT-01·02는 `UseCases/Contents/Listings`의 유즈케이스와 Query를 공유하며 API DI에 등록되어 있다. CT-03·04도 `UseCases/Contents/Searches`에 Core 유즈케이스를 구현하고 API DI에 등록했다. 목록 저장소(RP-45), 검색 저장소(RP-47), 조상 일괄 조회(RP-32)는 PostgreSQL로 구현해 등록했으며 endpoint 연결이 남아 있다. 검색 규칙 중 API 설계에 없던 부분은 [검색 기본값](#검색-기본값)에서 정했고 `.llm/api/content-transfer.md`의 검색 절에도 반영했다. 검색 색인 방식과 P2-08 성능 검증은 [추가로 정할 항목](#추가로-정할-항목)에 남아 있다.

## 공통 규칙

- `S`는 `/api/v2/spaces/{spacePublicId}`, `M`은 `S/mounts/{mountPublicId}`, `F`는 `M/folders/{folderPublicId}`다. 행위자는 활성 계정의 Session 사용자다. 설계상 MCP도 허용 대상이며 목록은 `files:read`, 검색은 `search:read` scope를 쓴다. MCP 연결은 후속 작업이다.
- **인가.** CT-01~03은 `MountAuthorizationFilter`가 Mount 유효 권한 `FILES_READ`를 확인하고, 권한 부족을 미존재와 같은 404로 마스킹한다(`maskPermissionDenied: true`). 유즈케이스는 `AuthorizedMountContext`를 받는다. CT-04는 Mount 목록(MT-01)처럼 `SpaceAuthorizationFilter`가 요구 권한 없이 Space 접근 자격만 확인한다. 그다음 유즈케이스가 Mount마다 유효 권한을 계산해 읽을 수 있는 Mount의 항목만 담는다. 조회이므로 Space와 Mount는 `ACTIVE`·`ARCHIVED`를 모두 허용한다. [Mount 유효 권한](../security/permissions.md#mount-유효-권한-계산)
- **Space 격리.** 저장소 조회는 항상 인가된 Space의 내부 ID와, 그 Space에 속하며 요청자가 읽을 수 있는 Mount의 내부 ID로 범위를 묶는다. 다른 Space나 읽을 수 없는 Mount의 항목은 이름이 같아도 나오지 않는다(기획서 PFR-012).
- **수명 주기.** 항목은 자신의 상태로만 거른다. 조상 폴더의 상태는 반영하지 않는다. 그래서 휴지통 처리 중인 폴더 아래에서 Worker가 아직 처리하지 않은 하위 항목은 `ACTIVE`로 보인다. 그런 파일의 원문 접근은 FL-03이 막는다. [File 표시 범위](file-use-cases.md#조회)

| 항목 상태 | 목록(CT-01·02) | 검색(CT-03·04) |
|---|---|---|
| `ACTIVE` | 표시 | `lifecycleStatus=ACTIVE`(기본)일 때 표시 |
| `TRASHING` | `lifecycleStatus`와 함께 표시 | `lifecycleStatus=TRASHING`일 때 표시 |
| `TRASHED` | 표시하지 않음(휴지통 목록에서 조회) | 표시하지 않음(휴지통 목록에서 조회). 조건으로 지정하면 400 |
| `RESTORING` | `lifecycleStatus`와 함께 표시 | 표시하지 않음. 조건으로 지정하면 400 |
| `PURGING`·`PURGED` | 표시하지 않음 | 표시하지 않음. 조건으로 지정하면 400 |

목록에는 그 위치의 이름을 점유한 항목, 즉 DB 이름 유일성 인덱스가 다루는 `ACTIVE`·`TRASHING`·`RESTORING` 항목이 나온다. 검색 열에서 기본값 `ACTIVE`는 API 설계를 따르고, `TRASHING`만 더 허용하며 `TRASHED`를 휴지통 목록에 맡기는 것은 [기본값 3](#검색-기본값)에서 정했다. 복원 중인 `RESTORING`은 잠깐이므로 검색하지 않는다([Trash 기본값 4](trash-use-cases.md#휴지통-기본값)).

- **읽기 전용.** 트랜잭션과 잠금을 쓰지 않으며 응답에 ETag나 항목 버전을 담지 않는다. 항목을 바꾸려면 상세(FD-02·FL-01)로 ETag를 받는다.
- **페이지.** [공통 cursor 계약](../../.llm/api/common-contract.md#7-cursor-pagination)을 따른다. `limit`은 기본 50, 1~100이고 페이지마다 바꿀 수 있다. 다음 항목이 없으면 `nextCursor`는 null이며 전체 개수는 주지 않는다. 저장 계층은 정렬 종류·정렬 그룹(또는 일치 단계)·정렬 값·PublicId를 담은 위치 토큰을 만든다. API의 `PageCursor`가 이 토큰을 요청자·route와, `cursor`·`limit`을 뺀 조회 조건에 묶어 서명한다. 다른 조건에 재사용하면 400 `CURSOR_INVALID`다. 페이지 사이에 항목이 추가·삭제되거나 이름이 바뀌어도 cursor는 유효하며 keyset 기준으로 이어서 읽는다.
- **최신 권한.** 페이지마다 필터가 최신 권한을 다시 평가한다. CT-04는 읽을 수 있는 Mount 집합도 페이지마다 다시 계산한다. 권한을 잃은 Mount의 항목은 다음 페이지부터 빠지고, 새로 읽을 수 있게 된 Mount의 항목은 cursor 위치 뒤의 것만 나온다.

## 유즈케이스 목록

| ID    | 유즈케이스              | 사용 주체 | API              | 행위자·조건                           | 성공 결과                                          |
| ----- | ------------------ | ----- | ---------------- | -------------------------------- | ---------------------------------------------- |
| CT-01 | Mount 최상위 항목 목록 조회 | API   | `GET M/children` | `FILES_READ`                     | 200, `items`, `nextCursor`                     |
| CT-02 | 폴더 하위 항목 목록 조회     | API   | `GET F/children` | `FILES_READ`, `ACTIVE` 폴더        | 200, `items`, `nextCursor`                     |
| CT-03 | Mount 안 파일·폴더 검색   | API   | `GET M/search`   | `FILES_READ`                     | 200, `items`, `nextCursor`                     |
| CT-04 | Space 전체 파일·폴더 검색  | API   | `GET S/search`   | Space 접근 자격, Mount별 `FILES_READ` | 200, `mountPublicId`를 더한 `items`, `nextCursor` |

구현은 기획서 로드맵에 맞춘다. CT-01·02는 Folder·File metadata(P2-02), CT-03·04는 search·tag(P2-08)와 함께 진행한다. 휴지통 목록, 관리자의 탐지 파일 목록, 공개 공유 탐색은 다른 유즈케이스가 맡는다. [경계](#다른-유즈케이스와의-경계)

## 항목

- **합 타입.** 목록과 검색은 같은 항목 합 타입을 쓴다. 폴더 항목은 `entryType: FOLDER`, `publicId`, `parentFolderPublicId`, `name`, `lifecycleStatus`, `updatedAt`을 담는다. 파일 항목의 필드와 `accessStatus`·`previewStatus`·`tags` 계산은 [File 유즈케이스의 목록 항목](file-use-cases.md#목록-항목)을 따른다. 파일 전용 필드를 폴더 항목에 null로 넣지 않고 OpenAPI `oneOf`로 나눈다. 내부 ID, 생성자, storage 정보, 버전은 담지 않는다. 파일은 Upload finalize 이후에만 생기므로 CT-01·02의 첫 구현에서는 폴더 항목 계약을 먼저 고정한다.
- **CT-04 항목.** 항목마다 소속 Mount의 `mountPublicId`를 더한다. CT-03의 항목은 모두 경로의 Mount에 속하므로 더하지 않는다.
- **위치(CT-03·04).** 검색 항목마다 최상위 폴더부터 부모 폴더까지의 `ancestors`(`folderPublicId`·`name`)를 더한다. 규칙은 [Folder 상세](folder-use-cases.md#조회)와 같고, Mount 최상위 항목은 빈 배열이다. 목록(CT-01·02)의 항목은 부모가 모두 같으므로 담지 않으며, 화면은 현재 폴더의 FD-02 `ancestors`로 위치를 그린다.
- **계산 위치.** 저장 계층은 파일 항목의 기본 필드(크기, MIME, 검사 상태, 격리 해제 시각)와 내부 ID만 반환한다. 유즈케이스는 파일이 하나라도 있는 페이지에서 스캔 설정을 한 번 읽고(`IMalwareScanPolicyReader`), 그 페이지에 있는 파일의 분석 결과와 태그도 한 번에 읽는다(`IFileAnnotationReader`). 이를 바탕으로 `accessStatus`·`previewStatus`·`tags`를 채운다. 빈 페이지와 폴더만 있는 페이지는 두 reader를 호출하지 않고 snapshot만으로 반환한다. 조회 결과에서 빠진 파일의 분석 결과와 태그는 비어 있는 것으로 계산하며, reader 오류는 그대로 전파한다. 미리보기 규칙을 Infrastructure 쿼리에 두지 않기 위해서다. FileAnalysis와 Tag를 구현하기 전에는 분석 결과와 태그가 비어 있다.
  - 검색은 페이지에 나온 부모 폴더들의 조상 사슬도 한 번에 읽는다(`IFolderAncestryBatchReader`). 겹치는 조상은 한 번만 읽으며, 깊이 상한 때문에 읽는 폴더는 많아야 페이지 항목 수 × 100개다.
- **시각.** 폴더의 `updatedAt`은 폴더 자신의 이름·위치·상태가 바뀐 시각이며 하위 항목이 바뀌어도 그대로다. 파일의 `updatedAt`은 검사 판정과 태그 변경(사용자 교체·자동 적용)으로도 바뀐다. 그래서 검사가 끝나거나 태그가 바뀌면 `UPDATED_AT` 정렬에서 위치가 바뀐다.

## 목록 (CT-01·02)

- **위치.** 두 경로는 같은 유즈케이스와 응답 형식을 쓰며 부모가 null인지만 다르다. CT-02는 경로의 폴더를 같은 Mount 안에서 찾는다. 없거나, 다른 Mount·Space의 폴더거나, 파일 PublicId거나, `PURGING`·`PURGED`이면 404다. `TRASHING`·`TRASHED`·`RESTORING`이면 409 `FOLDER_INVALID_STATUS`다. 부모 폴더 자신의 상태만 보며 그 조상은 확인하지 않는다.
- **query.** `type`(`ALL`·`FILE`·`FOLDER`, 기본 `ALL`), `sort`(`NAME`·`SIZE`·`UPDATED_AT`, 기본 `UPDATED_AT`), `direction`(`ASC`·`DESC`, 기본 `DESC`), `limit`, `cursor`다.
- **정렬.** `type=ALL`이면 방향과 관계없이 폴더 그룹을 먼저 반환한다. `NAME`은 비교 이름(trim한 이름의 `ToUpperInvariant` 결과)으로 정렬한다. 폴더에는 크기가 없으므로 `SIZE` 정렬에서도 폴더 그룹은 `NAME`으로 정렬한다. 정렬 값이 같으면 PublicId에 같은 방향을 적용한다.
- **경합.** 폴더 확인과 목록 조회 사이에 휴지통 요청이 끼어들어도 이미 확인한 한 페이지를 보여 줄 뿐이다. 다음 페이지를 요청할 때 폴더가 `TRASHING`이면 409다.

## 파일·폴더 검색 (CT-03·04)

두 유즈케이스 모두 Mount나 Space가 아니라 그 안의 파일과 폴더를 찾는다. CT-03은 경로의 Mount 안에서, CT-04는 Space에서 요청자가 읽을 수 있는 모든 Mount 안에서 함께 찾는다. 두 경로는 검색 범위만 다르고 조건·정렬·항목은 같다. 아래에서 근거가 "기본값"인 규칙은 API 설계에 없던 동작을 [검색 기본값](#검색-기본값)에서 정한 것이다.

### 조건

| query | 규칙 | 근거 |
|---|---|---|
| `q` | trim 후 1~200자. 공백으로 나눈 검색어는 10개까지 | 길이는 API 설계, 검색어 분리는 기본값 1 |
| `tagPublicId` | 반복 가능. 지정한 Tag가 모두 붙은 파일만 남긴다. 10개까지이며 중복은 하나로 본다 | 모두 포함은 API 설계, 개수는 기본값 4 |
| `type` | `ALL`·`FILE`·`FOLDER`, 기본 `ALL` | 값은 API 설계, 기본값은 목록과 같다 |
| `lifecycleStatus` | `ACTIVE`·`TRASHING` 중 하나, 기본 `ACTIVE` | 기본 `ACTIVE`는 API 설계, 허용 값은 기본값 3 |
| `sort` | `RELEVANCE`·`NAME`·`SIZE`·`UPDATED_AT`. 생략하면 `q`가 있을 때 `RELEVANCE`, 없을 때 `UPDATED_AT` | 값은 API 설계, 생략 시 정렬은 기본값 2 |
| `direction` | `ASC`·`DESC`, 기본 `DESC`. 적용되는 정렬이 `RELEVANCE`이면 보낼 수 없다 | 값은 API 설계, `RELEVANCE`와의 조합은 기본값 2 |
| `cursor`, `limit` | 공통 cursor 계약 | 공통 계약 |

`q`와 `tagPublicId` 중 하나 이상이 필요하다(기본값 4). 공백만 있는 `q`, 조건이 없는 요청, `q` 없는 `RELEVANCE`, `RELEVANCE`와 함께 보낸 `direction`은 400이다.

### 일치 규칙

- **이름.** v1의 `q`는 항목 이름만 비교한다. 검색어를 비교 이름과 같은 방식(trim 후 `ToUpperInvariant`)으로 정규화하므로 대소문자를 구분하지 않는다. 확장자는 이름의 일부이므로 `.pdf`로도 찾는다. MIME 형식과 태그 이름은 `q`로 찾지 않는다. [추가로 정할 항목](#추가로-정할-항목)
- **부분 문자열(기본값 1).** `q`를 공백으로 나눈 검색어가 모두 이름 어딘가에 들어 있으면 일치한다. 순서는 상관없으므로 `q3 보고서`는 `2026 Q3_보고서.pdf`와 일치한다. `%`·`_`도 글자 그대로 비교하며 와일드카드 문법은 없다. 저장소는 LIKE 특수 문자를 escape한다.
- **태그(기본값 4).** 붙어 있다는 것은 상세의 `tags`에 표시되는 연결, 즉 삭제되지 않은 연결 중 `ACTIVE` Tag에 연결된 것을 말한다. 사용자가 붙인 태그와 자동 태그를 구분하지 않는다. 폴더에는 태그가 없으므로 태그 조건이 있으면 폴더는 나오지 않는다. 없는 Tag, `DELETED` Tag, 다른 Space의 Tag를 지정하면 일치하는 파일이 없으므로 빈 페이지가 된다.
- **수명 주기(기본값 3).** `lifecycleStatus`와 상태가 같은 항목만 나온다. 휴지통에 들어간 `TRASHED` 항목은 검색하지 않으며 휴지통 목록에서 찾는다. [경계](#다른-유즈케이스와의-경계)

### 정렬

- **`RELEVANCE`(기본값 2).** 일치 단계, `updatedAt` 내림차순, PublicId 내림차순으로 정렬한다. 일치 단계는 정규화한 `q` 전체를 비교 이름과 비교해 1(같음), 2(`q`로 시작), 3(그 밖에 모든 검색어를 포함) 순이다. 폴더 그룹을 따로 두지 않는다. 단계를 셋으로 고정해 저장소가 단계마다 알맞은 인덱스로 나눠 읽을 수 있게 했다.
- **`NAME`·`SIZE`·`UPDATED_AT`(기본값 5).** 목록과 같은 순서를 쓴다. `type=ALL`이면 폴더 그룹이 먼저 오고, `SIZE`에서 폴더는 `NAME`으로 정렬하며, 정렬 값이 같으면 PublicId에 같은 방향을 적용한다.
- CT-04도 Mount를 구분하지 않고 하나의 순서로 정렬한다. PublicId는 Mount가 달라도 겹치지 않으므로 tie-breaker로 충분하다.

### 검색 범위

- **CT-03.** 필터가 확인한 Mount 하나가 범위다.
- **CT-04.** 페이지마다 다음 순서로 범위를 정한다. 먼저 MT-01과 같은 방식으로 최신 Space 인가 snapshot을 읽고(`ISpaceAuthorizationReader`), Space의 Mount를 모두 읽는다. `MountPermissionPolicy`로 Mount마다 유효 권한을 계산해 `FILES_READ`가 있는 Mount만 남긴 뒤, 남은 Mount ID 집합으로 한 번 검색한다. 남은 Mount가 없으면 검색 저장소를 호출하지 않고 빈 페이지를 반환한다.
  - `MOUNT_VIEW`가 없으면 `FILES_READ`도 남지 않는다. 그래서 요청자에게 보이지 않는 `PRIVATE` Mount와 `FILES_READ` 거부 덮어쓰기가 있는 Mount는 범위에서 빠진다. 보관된 Mount는 범위에 포함한다.
  - MT-01은 정렬된 후보를 읽은 뒤 권한으로 걸러 페이지를 채운다. 검색에서 같은 방식을 쓰면, 읽을 수 없는 큰 Mount의 일치 항목 때문에 한 페이지를 채우려고 여러 번 읽어야 한다. 그래서 범위를 먼저 정하고 그 결과에 페이지 제한을 적용한다. [Mount API 연결](../../.llm/api/mounts.md#space와-콘텐츠-api-연결)
  - Mount 수에는 상한이 없다. 다만 Mount는 Space를 나누는 상위 단위라서 수십 개 규모로 보고 페이지마다 모두 계산한다.

### 성능과 관측

- 목록과 검색은 Space당 항목 100만 건에서 p95 1초 이하여야 한다(기획서 12.1). P2-08의 100만 건 벤치마크로 확인하며 1~2자 검색어와 한글 검색어를 포함한다.
- 검색 색인 방식은 [추가로 정할 항목](#추가로-정할-항목)에 남아 있으며, 제안은 PostgreSQL의 콘텐츠 테이블을 직접 조회하는 것이다. 목록 정렬의 인덱스는 [Content Repository 기본값 2·3](../repositories/content-repositories.md#저장소-기본값), 태그 조건의 쿼리는 같은 문서의 기본값 4에서 정했다. 부분 문자열 검색의 인덱스와 쿼리 계획은 그 문서의 [정할 것](../repositories/content-repositories.md#정할-것)에 남아 있다.
- 검색어와 태그 조건은 로그에 남기지 않는다. 유즈케이스 로깅 데코레이터는 입력을 기록하지 않고, HTTP 로그는 query string 원문을 남기지 않는다. 2초 이상 걸린 검색은 느린 요청 Warning으로 남긴다. [로깅 지침](../../.llm/log/logging.md) · [유즈케이스 로깅](../adr/use-case-logging-decorator.md)

## 오류 계약

| 상황 | API 결과 |
|---|---|
| 잘못된 UUID, 허용하지 않는 `type`·`sort`·`direction`·`lifecycleStatus` 값, 범위 밖 `limit`, 검색어 규칙 위반, 검색 조건 없음, 태그 수 초과, `RELEVANCE`와 맞지 않는 `q`·`direction` | 400 `REQUEST_VALIDATION_FAILED` |
| 위조됐거나 조회 조건과 맞지 않는 cursor | 400 `CURSOR_INVALID` |
| Session 인증 실패 | 401 공통 인증 오류 |
| Space·Mount 미존재, Space 접근 자격 없음, `DELETING`·`DELETED` Space, CT-01~03의 `MOUNT_VIEW`·`FILES_READ` 부족, 다른 Mount·Space의 폴더, 폴더 자리의 파일 PublicId, `PURGING`·`PURGED` 폴더 | 404 `RESOURCE_NOT_FOUND` |
| CT-02의 폴더가 `TRASHING`·`TRASHED`·`RESTORING` | 409 `FOLDER_INVALID_STATUS` |
| PostgreSQL 가용성 장애 | 503 `DEPENDENCY_UNAVAILABLE` |

입력 검증 오류는 `details`의 필드 오류로 나간다. CT-04에서 읽을 수 있는 Mount가 없거나 일치하는 항목이 없으면 404가 아니라 빈 페이지다. 조회는 Space와 Mount의 두 상태를 모두 허용하므로 상태 때문에 409가 나지 않는다. 필터의 확인 순서와 마스킹은 [Folder 오류 계약](folder-use-cases.md#오류-계약)과 같다.

## 다른 유즈케이스와의 경계

- **휴지통 목록.** `GET M/trash`는 [Trash 유즈케이스](trash-use-cases.md#휴지통-목록-tr-01)가 맡는다. 검색은 `TRASHED` 항목을 다루지 않으므로 휴지통에 들어간 항목은 휴지통 목록에서만 찾는다. 휴지통 목록은 Mount마다 작업의 루트만 보여 주고 `trashedAt`·`purgeEligibleAt`을 담으며, 이름 조건과 휴지통 폴더의 하위 보기는 두지 않는다. [휴지통 목록 API](../../.llm/api/trash-tags.md#2-휴지통-목록)
- **관리자 파일 목록.** 탐지 파일을 Space 구분 없이 조회하는 FL-06은 File 유즈케이스가 맡는다.
- **공개 공유 탐색.** `POST /public/v2/shares/{shareToken}/browse`는 [Share Link 유즈케이스](share-link-use-cases.md#공개-탐색-sh-09)의 SH-09가 맡는다. 지정 폴더가 공유 root의 하위인지 확인하고 공개 필드만 담는다. 조건·기본값과 폴더 그룹 정렬은 CT-01·02와 같다. 공개 탐색의 목록은 `IContentChildrenReader`와 정렬·cursor 계약이 같고 `ACTIVE` 항목만 읽는 별도 포트 `IActiveContentChildrenReader`로 읽는다. 이 문서의 `ancestors`는 공유 root보다 위의 폴더까지 담으므로 공개 응답에 그대로 쓰지 않으며, 공개 응답의 위치는 공유 root 아래 부분만 담는다. [공개 탐색 API](../../.llm/api/sharing-public.md#5-공개-탐색)
- **업로드.** 진행 중인 업로드와 이름 예약은 목록과 검색에 나오지 않는다. 파일은 finalize가 커밋된 뒤부터 나온다.
- **태그.** 태그 정의 목록은 [Tag 유즈케이스](tag-use-cases.md)(`S/tags`)가 맡는다. 이 문서는 태그로 거르고 표시만 한다.

## Core 구현 계약

| 유즈케이스 | 입력 | 결과 |
|---|---|---|
| `ListContentChildrenUseCase` (CT-01·02) | `ListContentChildrenQuery(Mount, FolderPublicId?, Cursor, Limit, Type, Sort, Descending)` | `ContentEntryPageDto(Items, NextCursor)` |
| `SearchMountContentUseCase` (CT-03) | `SearchMountContentQuery(Mount, Criteria, Cursor, Limit)` | `ContentSearchPageDto(Items, NextCursor)` |
| `SearchSpaceContentUseCase` (CT-04) | `SearchSpaceContentQuery(Space, Criteria, Cursor, Limit)` | `ContentSearchPageDto(Items, NextCursor)` |

- `Mount`는 `AuthorizedMountContext`, `Space`는 `AuthorizedSpaceContext`다. `Criteria`는 `ContentSearchCriteria(Text?, TagPublicIds, Type, LifecycleStatus, Sort?, Descending?)`다. 생략한 정렬과 방향은 유즈케이스가 기본값으로 채운다. 검색어의 정규화와 분리는 Core가 맡고, 저장소에는 정규화한 `q` 전체와 검색어 목록을 넘긴다.
- 목록의 `Items`는 폴더·파일 항목의 합 타입 `ContentEntryDto` 목록이다. 검색의 `Items`는 `ContentSearchHitDto(MountPublicId, Ancestors, Entry)` 목록이며, API는 CT-03 응답에서 `mountPublicId`를 뺀다. `Ancestors`는 Folder·File 상세와 같은 `ContentAncestorDto(FolderPublicId, Name)` 목록이다.
- 세 유즈케이스는 `UseCases/Contents` 아래에 두고 `AddContentServices`에서 `AddLoggedUseCase`로 등록한다. CT-01·02의 목록 항목은 `FolderEntryDto`와 `FileEntryDto`이며, 유형 필터에는 `ContentEntryTypeFilter`를 쓴다.

포트 이름은 구현할 때 조정할 수 있지만 책임은 다음과 같이 나눈다.

| 포트 | 책임 |
|---|---|
| `IContentChildrenReader` | 한 위치의 `ACTIVE`·`TRASHING`·`RESTORING` 항목을 유형 필터·정렬·cursor 기준으로 한 페이지 읽는다. 항목은 내부 ID·Mount ID·기본 필드만 담은 snapshot이다. |
| `IActiveContentChildrenReader` | 공개 공유 탐색(SH-09)을 위해 같은 정렬·cursor·snapshot 계약으로 한 위치의 `ACTIVE` 항목만 읽는다. 상태 조건을 적용한 뒤 페이지를 자른다. |
| `IContentSearchReader` | Space 내부 ID, Mount 내부 ID 집합, 정규화한 검색 조건, cursor, limit으로 한 페이지를 읽는다. Space ID와 Mount ID 집합 모두로 범위를 묶고, 결과는 목록과 같은 snapshot이다. |
| Space Mount 조회 | CT-04를 위해 Space의 Mount를 권한 덮어쓰기와 함께 모두 읽는다. 기존 `IMountListCandidateReader`를 끝까지 순회하거나, 한 번에 읽는 포트를 둔다. |
| `IFolderAncestryBatchReader` | Space 내부 ID와 폴더 ID 집합으로 각 폴더부터 최상위까지의 사슬(PublicId·이름)을 한 번에 읽는다. 검색 항목의 `ancestors`에 쓴다. [Folder 포트](folder-use-cases.md#core-구현-계약) |

다음 포트와 정책은 재사용한다. CT-02의 부모 확인에는 `IFolderReader`, 항목 계산에는 `IFileAnnotationReader`·`IMalwareScanPolicyReader`·`FilePreviewPolicy`, CT-04의 인가 snapshot에는 `ISpaceAuthorizationReader`를 쓴다. 파일 snapshot에는 `File` 도메인 객체가 없으므로, `File.GetAccessStatus`의 계산을 공용 정책으로 분리한다. 이 정책은 검사 상태·격리 해제 시각·스캔 설정만 받으며, 상세와 목록·검색이 함께 쓴다. 태그 표시 규칙(`FileUseCaseSupport.ProjectTags`)과 분석 결과가 없을 때의 빈 snapshot 규칙도 재사용한다. 각 포트의 PostgreSQL 저장소 계약은 [Content Repository](../repositories/content-repositories.md)에 있다. [Repository 공통 계약](../repositories/persistence-repositories.md)

## 선행 변경

- **목록 계약(반영함).** `IContentChildrenReader`는 인가된 Space·Mount의 내부 ID를 받고 `ContentEntryReadPage`를 반환한다. 파일 snapshot의 기본 필드와 내부 ID를 사용한 [항목](#항목) 계산은 목록 유즈케이스가 맡는다. 공개 공유 탐색에는 이 포트에 조건을 더하지 않고, `ACTIVE` 항목만 읽는 별도 포트 `IActiveContentChildrenReader`를 두었다. 두 포트의 PostgreSQL 구현(RP-45·46)을 [Content Repository](../repositories/content-repositories.md#저장소-계약)에 맞춰 등록했다. [Share Link 기본값 9](share-link-use-cases.md#공유-기본값)
- **스키마.** Folder 유즈케이스에서 정한 대로 `directory_entries`·`folders`·`files`의 EF 엔티티를 만든다. 목록 인덱스 `idx_entries_mount_parent_live`의 조건은 `ACTIVE`에서 이름 유일성 인덱스와 같은 `ACTIVE`·`TRASHING`·`RESTORING`으로 맞춘다(`.llm/database/content.md`에는 반영함). `UPDATED_AT`·`SIZE` 정렬은 [Content Repository 기본값 2·3](../repositories/content-repositories.md#저장소-기본값)에서 정해 `.llm/database/content.md`에 반영했다. 검색에 쓸 인덱스는 [검색 색인](#추가로-정할-항목) 방식과 함께 정한다.
- **검색 계약.** 검색 Query·DTO·포트와 입력 검증 오류 코드를 추가한다. `CONTENT_LIST_LIMIT_INVALID`·`CONTENT_LIST_TYPE_INVALID`·`CONTENT_LIST_SORT_INVALID`는 재사용한다. 검색어 길이·개수, 태그 수, 허용하지 않는 `lifecycleStatus`, 조건 누락, `RELEVANCE`와 맞지 않는 `q`·`direction`에 쓸 코드는 구현할 때 추가한다. 검증 오류는 `PropertyName`을 담아 400 필드 오류로 나가므로 HTTP 카탈로그에 등록하지 않는다.
- **설계 문서.** Folder·File 유즈케이스의 목록 내용을 이 문서로 옮겼다. [검색 기본값](#검색-기본값)은 `.llm/api/content-transfer.md`의 검색 절에 허용 값·기본 정렬·검색어 규칙으로 반영했다.

## 검색 기본값

API 설계가 정하지 않은 검색 동작을 다음과 같이 정했다. 검색 색인 방식은 [추가로 정할 항목](#추가로-정할-항목)에 남아 있다.

| # | 항목 | 결정 | 고르지 않은 대안 |
|---|---|---|---|
| 1 | 검색어 일치 | `q`를 공백으로 나눈 검색어(10개까지)가 모두 이름에 들어 있으면 일치 | `q` 전체를 하나의 부분 문자열로 비교한다. 단순하지만 `q3 보고서`로 `Q3_보고서`를 찾지 못한다. |
| 2 | 기본 정렬과 `RELEVANCE` | `q`가 있으면 `RELEVANCE`(같음 → 접두 → 포함, 단계 안은 최근 변경 순), 없으면 `UPDATED_AT`. `RELEVANCE`에 `direction`을 보내면 400 | 기본을 항상 `UPDATED_AT`으로 둔다. 또는 trigram 유사도 점수로 정렬한다. 점수는 사용자가 예측하기 어렵고, 실수 값이라 cursor가 불안정하다. |
| 3 | `lifecycleStatus` 허용 값 | `ACTIVE`·`TRASHING` 중 하나이며 항목 자신의 상태로 비교. `TRASHED` 항목은 검색하지 않고 휴지통 목록에 맡긴다. 복원 중인 `RESTORING`도 검색하지 않는다 | `TRASHED`도 허용해 휴지통 트리의 하위 항목까지 각각 검색한다. 또는 기본을 목록처럼 `ACTIVE`·`TRASHING`으로 묶는다. |
| 4 | 검색 조건과 태그 | `q`·`tagPublicId` 중 하나 이상(태그만으로 검색 허용). 태그는 10개까지이며 모르는 Tag는 빈 결과 | `q`를 필수로 한다. 또는 모르는 Tag를 404로 알린다. |
| 5 | 검색의 `NAME`·`SIZE`·`UPDATED_AT` | 목록처럼 폴더 그룹을 먼저 둔다 | 그룹 없이 정렬 값만 쓰고 `SIZE`에서 폴더를 맨 뒤에 둔다. 최근에 바뀐 파일이 오래된 폴더에 밀리지 않는다. |

## 추가로 정할 항목

- **짧은 검색어와 한글.** 부분 문자열 인덱스로 예상하는 trigram은 3자 미만 검색어에 쓰이지 않는다. 일치 항목이 많으면 정렬 인덱스를 따라 읽다가 일찍 끝나지만, 드문 1~2자 검색어는 범위 전체를 읽을 수 있다. 또 PostgreSQL `pg_trgm`은 DB의 `LC_CTYPE`에 따라 한글을 단어 문자로 보지 않을 수 있다. 벤치마크 결과를 보고 최소 길이, 짧은 검색어의 접두 일치 제한, 쿼리 시간 제한과 초과 시 응답을 정한다.
- **검색 색인.** 제안은 콘텐츠 테이블을 직접 조회하고 별도 색인을 두지 않는 것이다. 이름 인덱스가 항목 행과 같은 트랜잭션에서 갱신되므로 업로드 finalize나 이름 변경이 커밋되면 바로 검색된다. 대안은 업로드 후처리에 비동기 검색 색인 작업을 두는 것이다. 분석 결과까지 검색할 수 있지만 반영이 늦다. 업로드 파이프라인은 이 결정 전까지 색인 작업을 두지 않는다. [업로드 후처리](../../.llm/pipeline/upload.md#5단계--후처리) 짧은 검색어 벤치마크와 함께 Repository 설계에서 정하며, 어느 쪽이든 검색 포트의 입출력은 같다.
- **메타데이터 검색 범위.** 기획서는 "이름·기본 메타데이터 검색"을 요구하지만, 이 문서는 이름과 유형·태그·수명 주기 조건만 다룬다. 태그 이름, MIME 형식을 `q`로 찾을지, `mimeType`·크기·변경 시각 범위 조건을 둘지 정한다.
- **폴더 범위 검색.** 현재 폴더 아래만 검색하는 조건이 없다. 경로를 저장하지 않으므로 하위 트리를 재귀로 읽어야 한다. 폴더 깊이가 100단계까지라 재귀 단계 수에는 상한이 있지만, 읽는 폴더 수는 하위 트리 크기에 비례한다.
- **이름 정규화.** 비교 이름에 Unicode 정규화를 적용하지 않으므로 macOS에서 온 NFD 이름은 NFC 검색어로 찾을 수 없다. Folder 유즈케이스의 NFC 정규화 결정에 검색어 정규화도 맞춘다.
- **MCP 감사.** 기획서는 MCP의 파일 검색을 감사할 수 있어야 한다고 정한다. 검색 호출을 AuditEvent로 남길지, 남긴다면 검색어를 저장할지 MCP 설계에서 정한다.

## 검증 기준

- **목록.** 폴더 그룹 우선, 정렬·방향·PublicId tie-breaker, `SIZE` 정렬의 폴더 이름순, 다른 폴더·`type`·`sort`에 재사용한 cursor의 400을 확인한다. `TRASHING`·`RESTORING` 항목은 보이고 `TRASHED` 항목은 보이지 않는다. 부모가 `TRASHING`·`TRASHED`·`RESTORING`이면 409, `PURGING`·`PURGED`이거나 다른 Mount의 폴더면 404다. `FILES_READ`를 거부한 덮어쓰기에서는 404이며, 페이지 사이의 권한 변경이 다음 페이지에 반영된다.
- **항목 계산.** 목록·검색의 파일 항목이 상세(FL-01)와 같은 `accessStatus`·`previewStatus`·`tags`를 계산하는지 확인한다. 파일이 있는 페이지마다 스캔 설정과 분석·태그를 한 번씩만 읽고, 빈 페이지와 폴더만 있는 페이지에서는 읽지 않는지도 확인한다.
- **위치.** 검색 항목의 `ancestors`가 최상위부터 부모까지의 순서인지, Mount 최상위 항목은 빈 배열인지 확인한다. CT-04에서는 Mount가 다른 항목도 각자의 사슬을 받고, 한 페이지의 조상 사슬은 한 번에 읽는다. 목록 항목에는 `ancestors`가 없다.
- **일치.** 대소문자만 다른 검색어, 순서를 바꾼 여러 검색어, 글자로 비교하는 `%`·`_`, 확장자 검색을 확인한다. 이름 밖의 메타데이터와만 맞는 항목은 나오지 않는다.
- **필터.** `type`, 여러 태그의 AND, 태그 조건에서의 폴더 제외를 확인한다. 사용자가 붙인 태그와 자동 태그는 모두 일치하고, `DELETED` Tag와 삭제된 연결은 일치하지 않으며, 모르는 Tag는 빈 결과다. 기본 검색은 `ACTIVE`만 보여 주고 `TRASHING`은 지정할 때만 보인다. `TRASHED`·`RESTORING`·`PURGING`·`PURGED`는 지정하면 400이고 어떤 조건에서도 나오지 않는다.
- **정렬·cursor.** `RELEVANCE`의 단계 순서와 단계 안의 순서를 확인한다. `q` 없는 `RELEVANCE`와 `RELEVANCE`에 보낸 `direction`은 400이다. `q`·태그·`lifecycleStatus`·`sort`를 바꿔 재사용한 cursor도 400이다. 데이터가 그대로이면 페이지 사이에 중복이나 누락이 없다.
- **범위와 인가.** CT-03은 `FILES_READ`가 없으면 404다. CT-04는 보이지 않는 `PRIVATE` Mount, `MOUNT_VIEW`만 있는 Mount, `FILES_READ` 거부 덮어쓰기가 있는 Mount의 항목을 빼고, 보관된 Mount의 항목은 넣는다. 읽을 수 있는 Mount가 없으면 검색 저장소를 호출하지 않고 빈 페이지를 반환한다. 다른 Space의 같은 이름 항목은 나오지 않고, 각 항목의 `mountPublicId`는 실제 소속과 같다. 페이지 사이에 Mount 권한을 바꾸면 다음 페이지부터 반영된다.
- **성능과 로그.** Space당 100만 건에서 목록과 검색(1~2자·한글 검색어 포함)이 p95 1초 이하인지 P2-08 벤치마크로 확인한다. 검색어와 태그 조건이 로그에 남지 않는지도 확인한다. [목록 테스트](../../tests/CloudSharp.Core.Tests/UseCases/Contents/Listings/ListContentChildrenUseCaseTests.cs)
