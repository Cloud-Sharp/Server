# Content Repository

Content 유즈케이스(CT-01~04)에 필요한 PostgreSQL 저장소 계약이다. 한 위치의 항목 목록, Mount·Space 범위의 파일·폴더 검색, 검색 항목의 위치와 파일 항목 계산에 쓰는 조회를 다룬다. 공개 공유 탐색(SH-09)의 `ACTIVE` 항목 목록도 목록과 정렬·cursor 계약이 같아서 이 문서에 둔다. 같은 `Contents/` 포트라도 트리 잠금(RP-29)과 이름 점유 확인(RP-34)은 쓰기 유즈케이스가 쓰므로 [Folder Repository](folder-repositories.md#저장소-계약)에 있다. [Content 유즈케이스](../use-cases/content-use-cases.md#core-구현-계약) · [콘텐츠 목록·검색 API](../../.llm/api/content-transfer.md#3-콘텐츠-목록) · [콘텐츠 테이블](../../.llm/database/content.md) · [공통 Repository 계약](persistence-repositories.md#공통-계약)

Core 포트와 이를 쓰는 유즈케이스(CT-01~04, SH-09)는 있고, 유즈케이스는 API DI에 등록되어 있다. 이 문서의 RP-45~47은 Infrastructure에 PostgreSQL 구현을 추가하고 scoped로 등록했다. 세 reader는 공용 `ExecuteReadAsync`에서 한 번의 no-tracking SQL 조회로 목록·검색 페이지와 Content cursor를 처리한다. 재사용하는 RP-12·20·30~32·38·40도 구현해 등록했다. 목록·검색 endpoint 연결과 SH-09의 ShareLink 저장소는 남아 있다. [Repository 규칙](../../src/CloudSharp.Infrastructure/Persistence/Repositories/README.md#contracts)

## 유즈케이스별 포트

| 유즈케이스 | 트랜잭션·잠금 | 포트 호출 순서 |
|---|---|---|
| CT-01 최상위 목록 | 없음 | RP-45(부모 `null`) → 페이지에 파일이 있으면 RP-40 → RP-38 |
| CT-02 폴더 하위 목록 | 없음 | RP-30 → 폴더를 보여 줄 수 있고 `ACTIVE`이면 그 폴더로 RP-45 → 페이지에 파일이 있으면 RP-40 → RP-38 |
| CT-03 Mount 검색 | 없음 | `FILES_READ`가 있으면 경로의 Mount로 RP-47 → 부모가 있는 항목이 있으면 그 부모들로 RP-32 → 페이지에 파일이 있으면 RP-40 → RP-38 |
| CT-04 Space 검색 | 없음 | RP-12 → RP-20을 끝까지 순회 → `FILES_READ`가 있는 Mount가 있으면 그 집합으로 RP-47 → CT-03과 같이 RP-32 → RP-40 → RP-38 |
| SH-09 공개 탐색 | 없음 | 링크 접근 조회 → 하위 폴더를 지정했으면 RP-30·31 → RP-46 → 페이지에 파일이 있으면 RP-40 → RP-38 → 접근 시각 갱신 |

모두 읽기이며, 페이지를 요청할 때마다 위 순서를 처음부터 실행한다. RP-32·38·40은 페이지마다 한 번씩만 부르고, 부를 대상(부모가 있는 항목, 파일)이 없으면 부르지 않는다. 앞 단계에서 끝나는 경우는 다음과 같다.

- CT-02는 RP-30의 폴더가 없거나, 다른 Mount·Space의 폴더거나, `PURGING`·`PURGED`이면 404다. `TRASHING`·`TRASHED`·`RESTORING`이면 409 `FOLDER_INVALID_STATUS`다.
- CT-03은 인가된 Mount의 유효 권한에 `FILES_READ`가 없으면 404다.
- CT-04는 RP-12로 읽은 최신 snapshot에서 Space가 없거나, 접근 자격이 없거나, Space가 `ACTIVE`·`ARCHIVED`가 아니면 RP-20을 부르지 않고 끝난다. 그다음 RP-20의 Mount마다 `MountPermissionPolicy`로 유효 권한을 계산해 `FILES_READ`가 있는 Mount만 남기며, 남은 Mount가 없으면 RP-47을 부르지 않고 빈 페이지를 반환한다.

RP-12·20·30~32·38·40은 다른 문서의 계약을 그대로 쓴다. 링크 접근 조회와 접근 시각 갱신은 ShareLink 포트다. [이 문서 밖의 포트](#이-문서-밖의-포트)

## 저장소 계약

| ID    | 작업·Core 포트                                                                                                                                | 주요 호출 경로·입력                                                                                                                      | 결과와 계약                                                                                                                                                                                                                                                                               | 현황        |
| ----- | ----------------------------------------------------------------------------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ | --------- |
| RP-45 | 위치 목록 조회 · [IContentChildrenReader](../../src/CloudSharp.Core/Abstractions/Persistence/Contents/IContentChildrenReader.cs)                | CT-01·02 · Space·Mount 내부 ID, 부모 폴더 내부 ID(`null`은 최상위), cursor, 한도(1~100), 유형 필터, 정렬(`NAME`·`SIZE`·`UPDATED_AT`)과 방향             | 같은 Space·Mount의 그 위치에서 `ACTIVE`·`TRASHING`·`RESTORING` 항목을 유형으로 거르고 [목록 정렬](#목록-rp-4546)대로 한 페이지를 읽어 `ContentEntryReadPage`로 반환한다. 부모 폴더의 상태는 보지 않으며, 부모가 지정 Mount에 없으면 빈 페이지다. 다음 항목이 없으면 `NextCursor`는 `null`이다. 형식이 틀렸거나 요청한 정렬과 맞지 않는 cursor는 `CURSOR_INVALID`다.                 | 구현 · 등록 |
| RP-46 | 공개 위치 목록 조회 · [IActiveContentChildrenReader](../../src/CloudSharp.Core/Abstractions/Persistence/Contents/IActiveContentChildrenReader.cs) | SH-09 · Space·Mount 내부 ID, 공유 root나 그 아래 폴더의 내부 ID(필수), RP-45와 같은 cursor·한도·유형·정렬·방향                                             | RP-45와 같은 정렬·cursor·snapshot 계약으로 `ACTIVE` 항목만 반환한다. 상태 조건을 적용한 뒤 페이지를 자르므로, 숨긴 `TRASHING`·`RESTORING` 항목 때문에 페이지가 덜 차지 않는다. 폴더가 공유 root 안에 있는지와 폴더·조상의 상태는 SH-09가 먼저 확인한다. root는 링크 접근 조회로, 하위 폴더는 RP-30·31로 확인한다.                                                                  | 구현 · 등록 |
| RP-47 | 콘텐츠 검색 · [IContentSearchReader](../../src/CloudSharp.Core/Abstractions/Persistence/Contents/IContentSearchReader.cs)                      | CT-03(경로의 Mount)·CT-04(읽을 수 있는 Mount 전체) · Space 내부 ID, Mount 내부 ID 집합(비어 있지 않음), `ContentSearchReadCriteria`, cursor, 한도(1~100) | Space ID와 Mount ID 집합 모두로 범위를 묶고, 이름·태그·유형·수명 주기 조건에 맞는 파일·폴더를 [검색 정렬](#검색-rp-47)대로 한 페이지 읽어 `ContentEntryReadPage`로 반환한다. 항목은 RP-45와 같은 snapshot이며, 부모가 있으면 부모 폴더의 내부 ID와 PublicId를 함께 담는다. 요청하지 않은 Mount의 항목이 섞이면 UseCase가 `InvalidOperationException`을 던진다. cursor 오류는 RP-45와 같다. | 구현 · 등록 |

## 목록 (RP-45·46)

- **범위.** `space_id`·`mount_id`와 `parent_folder_id`(최상위는 `IS NULL`)로 읽는다. Space ID까지 묶는 것은 Content 유즈케이스의 Space 격리 규칙이다. 부모 폴더가 다른 Mount에 있으면 조건에 맞는 행이 없으므로 빈 페이지다. [Content 공통 규칙](../use-cases/content-use-cases.md#공통-규칙)
- **수명 주기.** RP-45는 이름 유일성 인덱스 `ux_entries_parent_name_live`와 같은 `ACTIVE`·`TRASHING`·`RESTORING`을, RP-46은 `ACTIVE`만 읽는다. 항목 자신의 상태만 보며 조상 폴더의 상태는 반영하지 않는다. [Share Link 기본값 9](../use-cases/share-link-use-cases.md#공유-기본값)
- **정렬.** `type=ALL`이면 방향과 관계없이 폴더 그룹이 먼저다. `NAME`은 `normalized_name`, `SIZE`는 `files.size_bytes`(폴더 그룹은 `normalized_name`), `UPDATED_AT`은 `directory_entries.updated_at`으로 정렬한다. 정렬 값이 같으면 PublicId에 같은 방향을 적용한다. [Content 목록](../use-cases/content-use-cases.md#목록-ct-0102)
  - `directory_entry_type_t`의 값 순서는 `FILE`·`FOLDER`다. `entry_type` 정렬에 기대면 오름차순에서 파일 그룹이 먼저 오므로, 그룹 순서는 쿼리에서 따로 정한다.
  - 같은 위치에서 이름을 점유한 항목끼리는 비교 이름이 유일하다(`ux_entries_parent_name_live`). 그래서 목록의 `NAME` 정렬에서는 PublicId까지 비교할 일이 없다.
- **항목.** 폴더는 `FolderEntryReadSnapshot`, 파일은 `files`와 조인해 크기·MIME·검사 상태·격리 해제 시각을 더한 `FileEntryReadSnapshot`이다. 둘 다 내부 ID, Mount ID, PublicId, 부모 PublicId(최상위는 `null`), 표시 이름, 수명 주기, `updated_at`을 담는다. [snapshot](../../src/CloudSharp.Core/Abstractions/Persistence/Contents/ContentEntryReadSnapshot.cs)
  - 분석·태그·접근 상태·미리보기 상태는 담지 않는다. UseCase가 페이지의 파일 ID로 RP-38·40을 한 번씩 읽어 계산한다. 미리보기 규칙을 Infrastructure 쿼리에 두지 않기 위해서다. [Content 항목](../use-cases/content-use-cases.md#항목)
  - 목록 UseCase는 `ParentFolderId`를 읽지 않는다. 이 값은 검색이 조상 사슬을 읽을 때만 쓴다.
- **cursor와 페이지.** cursor는 정렬 종류, 정렬 그룹, 정렬 값, PublicId를 담은 저장 계층 위치 토큰이며, 다음 페이지는 그 위치보다 뒤인 행만 읽는다. 요청자·route·조회 조건에 묶어 서명하는 일은 API의 [PageCursor](../../src/CloudSharp.Api/Contracts/Paging/PageCursor.cs)가 맡으므로, 저장소는 토큰 형식과 요청한 정렬에 맞는지만 확인한다. 페이지 사이에 항목이 추가·삭제되거나 이름이 바뀌어도 cursor는 유효하다.
  - 유형 필터는 토큰에 담지 않으므로, 토큰의 그룹이 요청한 유형과 달라도 `CURSOR_INVALID`가 아니라 위치로 해석한다. `type=FILE`에 폴더 그룹 토큰을 넘기면 파일 그룹의 처음부터 읽는다. 폴더 그룹이 방향과 관계없이 먼저이므로, `type=FOLDER`에 파일 그룹 토큰을 넘기면 그 위치 뒤에 폴더가 없어 빈 페이지다. RP-43처럼 `limit + 1`번째 행이 있을 때만 다음 cursor를 발급한다. 토큰 형식은 [기본값 1](#저장소-기본값)이다.
- **부모 확인과 경합.** 부모 폴더의 존재·소속·상태는 CT-02가 RP-30으로, SH-09가 링크 접근 조회나 RP-30·31로 먼저 확인하며 저장소는 다시 보지 않는다. 확인과 목록 조회 사이에 휴지통 요청이 끼어들어도 이미 확인한 한 페이지를 보여 줄 뿐이며, 다음 페이지를 요청할 때 다시 확인한다.

## 검색 (RP-47)

- **범위.** `space_id`와 `mount_id = ANY(Mount ID 집합)`로 읽는다. CT-03은 경로의 Mount 하나를, CT-04는 페이지마다 다시 계산한 읽을 수 있는 Mount 전체를 넘긴다. 읽을 수 있는 Mount가 없으면 CT-04가 RP-47을 부르지 않으므로, 빈 집합으로는 호출되지 않는다.
- **조건 값.** `ContentSearchReadCriteria`는 Core가 정규화하고 기본값을 채운 값이며, 저장소는 받은 값을 그대로 쓴다.
  - `NormalizedText`는 trim 후 `ToUpperInvariant`한 `q` 전체이며, `q`가 없으면 `null`이다. `Terms`는 이를 공백으로 나눈 10개 이하의 검색어다.
  - `TagPublicIds`는 중복 없는 10개 이하의 Tag PublicId다. `LifecycleStatus`는 `ACTIVE`·`TRASHING` 중 하나다.
  - `Sort`는 생략 기본값을 채운 정렬이며, `RELEVANCE`는 `q`가 있을 때만 온다.
- **이름.** `Terms`가 모두 `normalized_name`에 부분 문자열로 들어 있으면 순서와 관계없이 일치한다. LIKE 특수 문자(`%`·`_`와 escape 문자)는 escape해 글자 그대로 비교한다. 이름과 검색어는 Core가 같은 방식으로 정규화했으므로 `upper`·`ILIKE`로 대소문자를 다시 바꾸지 않는다. `NormalizedText`가 `null`이면 이름 조건이 없다. [Content 일치 규칙](../use-cases/content-use-cases.md#일치-규칙)
- **태그.** `TagPublicIds`가 있으면 그 Tag가 모두 붙은 파일만 남기며 폴더는 나오지 않는다. 붙어 있다는 것은 RP-38의 태그 projection처럼, 삭제되지 않은 `file_tags` 연결이 `ACTIVE` Tag를 가리킨다는 뜻이다. 사용자가 붙인 태그와 자동 태그를 구분하지 않는다. 없는 Tag, `DELETED` Tag, 다른 Space의 Tag가 하나라도 있으면 일치하는 파일이 없으므로 빈 페이지다.
  - 먼저 `TagPublicIds`를 같은 Space의 `ACTIVE` Tag 내부 ID로 바꾼다. 찾은 Tag가 요청보다 적으면 항목을 읽지 않고 빈 페이지를 반환한다.
  - 그다음 내부 ID로 `idx_file_tags_tag_mount_file`을 읽어 그 Tag가 모두 붙은 파일 ID를 모으고, 그 파일의 항목만 읽는다. 항목마다 연결을 확인하지 않는다([기본값 4](#저장소-기본값)).
  - 두 조회는 트랜잭션 없이 따로 읽는다. 그 사이에 Tag가 삭제·병합되어도, 그 Tag를 가리키던 삭제되지 않은 연결은 같은 트랜잭션에서 제거되거나 대상 Tag로 옮겨진다([Tag Repository RP-56](tag-repositories.md#저장)). 그래서 삭제된 Tag로 파일이 일치하지 않는다.
- **유형·수명 주기.** `Type`으로 `entry_type`을 거르고, `lifecycle_status`가 `LifecycleStatus`와 같은 항목만 읽는다. 조상 폴더의 상태는 반영하지 않는다.
- **정렬.** [Content 정렬](../use-cases/content-use-cases.md#정렬)을 따른다.
  - `RELEVANCE`는 일치 단계, `updated_at` 내림차순, PublicId 내림차순이다. 단계는 `normalized_name`이 `NormalizedText`와 같으면 1, `NormalizedText`로 시작하면 2, 그 밖이면 3이다. 폴더 그룹을 두지 않고 `Descending`은 쓰지 않는다.
  - `NAME`·`SIZE`·`UPDATED_AT`은 [목록](#목록-rp-4546)과 같은 순서다. 검색에는 여러 위치의 항목이 섞이므로 비교 이름이 같은 항목이 생기며, 이때 PublicId로 순서를 정한다.
  - CT-04도 Mount를 구분하지 않고 하나의 순서로 정렬한다. PublicId는 Mount가 달라도 겹치지 않는다.
- **항목.** RP-45와 같은 snapshot이다. 부모가 있는 항목은 `ParentFolderId`(부모 폴더 내부 ID)와 `ParentFolderPublicId`를 함께 담고, 최상위 항목은 둘 다 `null`이다. UseCase는 페이지의 부모 ID 집합으로 RP-32를 한 번 부르고, 사슬이 없거나 사슬의 첫 폴더가 `ParentFolderPublicId`와 다르면 요청 전체를 404로 끝낸다. 그래서 두 값은 같은 부모 폴더를 가리켜야 한다. [검색 페이지 조립](../../src/CloudSharp.Core/UseCases/Contents/Searches/ContentSearchPageReader.cs)
- **cursor와 페이지.** 목록과 같은 위치 토큰과 발급 규칙을 쓴다. `NAME`·`SIZE`·`UPDATED_AT`에서 그룹과 유형 필터가 다른 토큰도 목록과 같이 위치로 해석한다. `RELEVANCE`는 정렬 그룹 대신 일치 단계를 담는다. `RELEVANCE`와 `UPDATED_AT` 토큰은 값이 모두 `updated_at`이므로 토큰의 정렬 종류로 구분한다.

## 트랜잭션과 일관성

- **트랜잭션.** RP-45~47은 트랜잭션과 잠금 없이 호출되며 트랜잭션을 요구하지 않는다. RP-30~32처럼 공용 `ExecuteReadAsync`로 읽고, 정렬과 조건이 복잡하면 RP-32·39처럼 `Database.SqlQuery`로 SQL을 직접 쓸 수 있다. 알려진 가용성 장애는 `DEPENDENCY_UNAVAILABLE`이며, 저장값을 변환할 수 없으면 예외를 호출자에게 전파한다. [공통 계약](persistence-repositories.md#공통-계약)
- **조회 사이의 경합.** Content 유즈케이스는 트랜잭션을 쓰지 않으므로, 한 요청 안에서도 RP-45·47과 그 뒤의 RP-32·38·40은 따로 읽는다. 그 사이에 커밋된 이동, 태그 교체, 검사 판정은 응답의 `ancestors`, 태그, 접근 상태에 반영될 수 있다. 권한과 CT-04의 Mount 집합은 다음 페이지를 요청할 때 다시 계산한다. [Content 공통 규칙](../use-cases/content-use-cases.md#공통-규칙)

## 이 문서 밖의 포트

Content 유즈케이스와 SH-09가 쓰지만 다른 문서가 계약을 정하는 포트다.

| 포트 | 쓰는 유즈케이스 | 계약을 정하는 곳 | 현황 |
|---|---|---|---|
| RP-12 `ISpaceAuthorizationReader` | CT-04(최신 Space 인가 snapshot) | [Space Repository](space-repositories.md#저장소-계약) | 구현 |
| RP-20 `IMountListCandidateReader` | CT-04(Space의 Mount와 권한 덮어쓰기를 batch 100으로 `HasMore`가 거짓이 될 때까지 읽음) | [Mount Repository](mount-repositories.md#저장소-계약) | 구현 |
| RP-30 `IFolderReader` | CT-02(부모 폴더), SH-09(지정한 폴더) | [Folder Repository](folder-repositories.md#저장소-계약) | 구현 |
| RP-31 `IFolderAncestryReader` | SH-09(공유 root 안인지와 조상 상태) | [Folder Repository](folder-repositories.md#저장소-계약) | 구현 |
| RP-32 `IFolderAncestryBatchReader` | CT-03·04(검색 항목의 `ancestors`) | [Folder Repository](folder-repositories.md#저장소-계약) | 구현 |
| RP-38 `IFileAnnotationReader` | CT-01~04, SH-09(미리보기·태그) | [File Repository](file-repositories.md#저장소-계약) | 태그 projection 구현 · 분석 projection 후속 |
| RP-40 `IMalwareScanPolicyReader` | CT-01~04, SH-09(접근 상태) | [File Repository](file-repositories.md#저장소-계약) | `Default` 반환 · 설정 저장소 후속 |
| `IMountAuthorizationService`(RP-23·12), `ISpaceAuthorizationService`(RP-12) | CT-01~03은 [Mount 인가 필터](../../src/CloudSharp.Api/Endpoints/Mounts/MountAuthorizationFilter.cs), CT-04는 [Space 인가 필터](../../src/CloudSharp.Api/Endpoints/Spaces/SpaceAuthorizationFilter.cs)가 유즈케이스 전에 호출 | [Mount Repository](mount-repositories.md#저장-선행-조건과-트랜잭션) · [Space Repository](space-repositories.md#저장소-계약) | 구현 · endpoint와 함께 연결 |
| `IShareLinkAccessReader`, `IShareLinkDownloadCounter` | SH-09(링크 접근 조회, 접근 시각 갱신) | [Share Link 유즈케이스](../use-cases/share-link-use-cases.md#core-구현-계약) | 구현 · 등록 |

## 저장소 기본값

Content 유즈케이스와 `.llm` 설계가 정하지 않아 이 문서에서 정한 저장소 동작이다. 모두 확정했다. 정렬 인덱스는 Content 유즈케이스가 Repository 설계에 맡긴 항목이며, `.llm/database/content.md`에 반영했다. 태그 조건의 쿼리(기본값 4)는 SQL 측정으로 정했고 같은 문서에 반영했다.

| # | 항목 | 결정 | 고르지 않은 대안 |
|---|---|---|---|
| 1 | cursor 토큰 형식 | RP-45~47이 함께 쓰는 Content 전용 위치 토큰을 `Repositories/Contents/`에 둔다. 버전, 정렬 종류(`NAME`·`SIZE`·`UPDATED_AT`·`RELEVANCE`), 정렬 그룹이나 일치 단계, 정렬 값(비교 이름·크기·`updated_at` 중 정렬에 맞는 하나), PublicId를 담는다. 정렬 종류가 요청한 정렬과 다르거나, 그룹·단계와 값의 종류가 정렬 종류와 맞지 않으면 `CURSOR_INVALID`다. 폴더 그룹의 `NAME`·`SIZE` 토큰이나 `RELEVANCE`·`UPDATED_AT` 토큰처럼 값의 종류가 같은 토큰도 정렬 종류로 구분한다. 방향과 유형 필터는 담지 않는다. 공용 [KeysetCursor](../../src/CloudSharp.Infrastructure/Persistence/Repositories/KeysetCursor.cs)는 그대로 둔다. 한 도메인만 쓰는 helper는 그 도메인 폴더에 두는 저장소 규칙과 같다. | (a) `KeysetCursor`를 그룹과 여러 값 종류로 넓힌다. 정렬 시각과 PublicId만 쓰는 다른 목록 reader의 형식 검사와 테스트까지 함께 바뀐다. (b) 정렬 종류 없이 값의 종류로만 정렬을 구분한다. 폴더 그룹의 `NAME`·`SIZE` 토큰과 `RELEVANCE`·`UPDATED_AT` 토큰을 구분하지 못한다. |
| 2 | `UPDATED_AT` 목록 인덱스 | `directory_entries`에 `idx_entries_mount_parent_updated` `(mount_id, parent_folder_id, entry_type, updated_at, public_id)` 부분 인덱스를 `ux_entries_parent_name_live`와 같은 수명 주기 조건으로 둔다. 기본 정렬이 `UPDATED_AT`이라 대부분의 첫 페이지가 이 순서다. 파일의 검사 판정·태그 변경 때 `updated_at`을 갱신하면 HOT 갱신이 되지 못해 다른 인덱스까지 다시 쓴다. `NAME`은 기존 `idx_entries_mount_parent_live`를 쓴다. | 인덱스 없이 그 위치의 항목을 모두 읽어 정렬한다. 쓰기 비용은 없지만, 큰 폴더에서는 첫 페이지마다 위치 전체를 정렬한다. |
| 3 | `SIZE` 정렬 | 새 인덱스 없이 그 위치의 파일을 `files`와 조인해 크기순으로 정렬한다. 비용이 그 위치의 파일 수에 비례하므로 P2-08 벤치마크로 확인하고, 목표를 넘으면 크기를 `directory_entries`에 복제해 인덱스를 둔다. 파일 크기는 생성 후 바뀌지 않아 복제 값이 어긋날 일이 없다. | (a) 처음부터 크기를 복제하고 인덱스를 둔다. 폴더 행에는 쓰지 않는 열과 쓰기 비용이 생긴다. (b) `files`에 부모 폴더를 복제한다. 이동할 때마다 함께 바꿔야 한다. |
| 4 | 태그 조건 쿼리 | 요청한 Tag PublicId를 먼저 같은 Space의 `ACTIVE` Tag 내부 ID로 바꾸고, 하나라도 없으면 항목을 읽지 않고 빈 페이지로 끝낸다. 항목 조건은 내부 ID로 `file_tags`를 읽는 `entry.id IN (...)` 하위 쿼리다. Tag가 하나면 `link.tag_id = @tag_id`로 그 Tag의 파일을 모으고, 여럿이면 `link.tag_id = ANY(@tag_ids)`를 `file_id`로 묶어 `COUNT(DISTINCT link.tag_id)`가 Tag 수와 같은 파일만 남긴다. 내부 ID를 값으로 넘겨야 PostgreSQL이 `file_tags.tag_id` 통계로 Tag별 연결 수를 추정한다. 그래서 연결이 적은 Tag는 그 파일만 찾아가고, 연결이 많은 Tag는 항목을 한 번 읽어 해시로 맞춘다. Mount 1(파일 15만 개)에서 50개를 읽을 때 연결 19개인 Tag는 1,053,852 → 160 버퍼, 2.2만 개인 Tag는 1,164,287 → 4,182 버퍼, 두 Tag는 1,693,056 → 13,097 버퍼였다. [RP-47 태그 조건 SQL 벤치마크](../../benchmarks/sql/README.md#rp-47-태그-조건) | (a) 항목마다 그 파일의 연결을 세는 상관 하위 쿼리. 범위의 모든 항목에서 Tag와 연결을 다시 찾아, 검색어가 없으면 한 페이지에 105만~169만 버퍼를 읽는다. (b) Tag 조인과 `GROUP BY`·`HAVING`을 한 문장에 둔다. PostgreSQL이 `HAVING`을 통과할 행 수를 추정하지 못해, 연결이 많은 Tag도 파일마다 항목을 따로 찾는다. 2.2만 개 Tag에 17.7만 버퍼를 읽고, 검색어와 함께 쓰면 (a)의 1.4만보다 많은 8.9만 버퍼를 읽는다. (c) Tag마다 `IN` 하위 쿼리를 둔다. 두 Tag까지는 가장 적게 읽지만, Tag 10개에서 계획에만 32 ms가 든다. |

## 선행 변경

- **태그 조건.** `tags`·`file_tags`의 EF 매핑은 있다. RP-47의 태그 조건은 [Tag Repository](tag-repositories.md#조회)와 같은 기준(삭제되지 않은 연결이 `ACTIVE` Tag를 가리킴)으로 두 테이블을 읽으며, Tag 저장소·RP-38 태그 projection과 같은 P2-08 작업이다. 쿼리 형태는 [기본값 4](#저장소-기본값)다. [파일 분석과 태그 표시](../decisions/follow-up-use-cases.md#파일-분석과-태그-표시)
- **인덱스.** 기본값 2의 `UPDATED_AT` 인덱스를 [DirectoryEntryConfiguration](../../src/CloudSharp.Infrastructure/Persistence/Configurations/DirectoryEntryConfiguration.cs)과 [기존 DB용 SQL](../../ops/migrations/add_listing_indexes.sql)에 반영했다. [목록 SQL 벤치마크](../../benchmarks/sql/README.md#목록-인덱스)에서 유형별로 페이지를 자를 때 최상위는 `parent_folder_id IS NULL`과 함께 `ORDER BY parent_folder_id DESC, updated_at DESC, public_id DESC`를 써야 위치 전체 재정렬을 피했다. 기본값 3의 크기 복제는 벤치마크가 목표를 넘을 때만 한다.
- **등록(반영함).** RP-45~47을 [AddPostgreSqlPersistence](../../src/CloudSharp.Infrastructure/Persistence/DbContext/PersistenceServiceCollectionExtensions.cs)에 scoped로 등록했다. RP-12·20·30~32·38·40도 등록되어 있다. CT-01~04는 구현된 Content reader를 사용하며, SH-09는 RP-46 외에 ShareLink 접근·기록 포트와 endpoint 연결이 남아 있다. 구현하지 않은 ShareLink 스켈레톤은 등록하지 않는다.
- **설계 문서와 주석(반영함).** 기본값 2·3을 [콘텐츠 테이블](../../.llm/database/content.md#인덱스)의 `directory_entries` 인덱스와 [Content 유즈케이스](../use-cases/content-use-cases.md#선행-변경)의 스키마·성능 항목에 반영했다. Content·[Share Link](../use-cases/share-link-use-cases.md#선행-변경) 유즈케이스 문서의 공개 탐색 포트 설명은 RP-46에 맞췄다. `IContentChildrenReader` 주석에는 [Trash 기본값 4](../use-cases/trash-use-cases.md#선행-변경)에 따라 `RESTORING`을 더했다.

## 정할 것

- **검색 인덱스와 쿼리 계획.** [Content의 추가로 정할 항목](../use-cases/content-use-cases.md#추가로-정할-항목)에서 검색 색인 방식과 짧은 검색어·한글 처리를 정한 뒤, P2-08의 100만 건 벤치마크와 [SQL 벤치마크](../../benchmarks/sql/README.md)로 정한다. 태그 조건은 `file_tags (tag_id, mount_id, file_id)`에서 시작하도록 [기본값 4](#저장소-기본값)에서 정했다. 남은 후보는 다음과 같다.
  - 3단계(포함): `normalized_name`의 `pg_trgm` GIN 인덱스. 3자 미만 검색어에는 쓰이지 않고, DB의 `LC_CTYPE`에 따라 한글을 단어 문자로 보지 않을 수 있다.
  - 1·2단계(같음·접두): `normalized_name`의 B-tree. 접두 비교에 쓰려면 패턴 연산자 클래스(`varchar_pattern_ops`)나 `C` collation이 필요하다.
  - Space 범위의 `UPDATED_AT`·`NAME` 정렬: Mount 집합 조건과 정렬을 함께 처리할 인덱스가 없어, 일치 항목이 많으면 정렬 비용이 커진다.

## 검증 기준

PostgreSQL 통합 테스트로 다음을 확인한다.

- **목록 범위·상태.** 다른 Space·Mount·위치의 항목은 나오지 않으며, 최상위(`null`)와 폴더 하위는 서로 다른 위치다. RP-45는 `ACTIVE`·`TRASHING`·`RESTORING`을, RP-46은 `ACTIVE`만 반환하고, 둘 다 `TRASHED`·`PURGING`·`PURGED`는 반환하지 않는다. 조상이 `TRASHING`이어도 `ACTIVE` 항목은 나온다. 다른 Mount의 폴더 ID로 조회하면 빈 페이지다.
- **목록 정렬.** 세 정렬과 두 방향 모두 `type=ALL`에서 폴더 그룹이 먼저다. `SIZE`에서 폴더는 이름순이다. 같은 `updated_at`·크기는 PublicId에 같은 방향을 적용한다. `type`이 `FILE`·`FOLDER`이면 그 유형만 나온다.
- **cursor.** 동률과 그룹 경계를 지나는 페이지에서도 누락과 중복이 없고, 마지막 페이지의 `NextCursor`는 `null`이다. 페이지 사이에 항목을 추가·삭제하거나 이름을 바꿔도 다음 페이지를 읽는다. 형식이 틀린 cursor와 다른 정렬의 cursor는 값의 종류가 같아도 `CURSOR_INVALID`다. 그룹이 유형 필터와 다른 cursor는 위치로 해석해, `FILE`에서는 파일의 처음부터 읽고 `FOLDER`에서는 빈 페이지다. RP-46은 숨긴 항목이 끼어 있어도 페이지를 한도까지 채운다.
- **항목.** 파일 snapshot은 크기, MIME, 검사 상태, 격리 해제 시각을 그대로 담는다. 폴더·파일 모두 부모 PublicId(최상위는 `null`)와 `updated_at`을 담는다.
- **검색 범위.** Mount 집합 밖의 Mount와 다른 Space에 있는 같은 이름의 항목은 나오지 않는다. 여러 Mount의 항목을 하나의 순서로 반환한다.
- **일치.** 대소문자만 다른 검색어, 순서를 바꾼 여러 검색어, 글자 그대로 비교하는 `%`·`_`·escape 문자, 확장자 검색을 확인한다. MIME 형식처럼 이름 밖의 값과만 맞는 항목은 나오지 않는다.
- **태그.** 여러 태그의 AND, 태그 조건에서의 폴더 제외, 사용자 태그와 자동 태그의 일치를 확인한다. 삭제된 연결과 `DELETED` Tag는 일치하지 않고, 모르는 Tag가 하나라도 있으면 빈 페이지다.
- **검색 상태·정렬.** `ACTIVE`·`TRASHING` 조건은 정확히 그 상태만 반환한다. `RELEVANCE`는 같음·접두·포함 순이고 단계 안에서는 `updated_at`·PublicId 내림차순이다. `NAME`·`SIZE`·`UPDATED_AT`은 목록과 같은 순서다.
- **부모 ID.** 부모가 있는 항목은 부모 폴더의 내부 ID와 PublicId가 같은 폴더를 가리키고, 최상위 항목은 둘 다 `null`이다.
- **성능.** Space당 100만 건에서 목록과 검색(1~2자·한글 검색어 포함)이 p95 1초 이하인지 P2-08 벤치마크로 확인한다.
- **태그 조건의 SQL 계획.** [sqlbench `tag-ports`](../../benchmarks/sql/README.md#rp-47-태그-조건)가 고정한다. `idx_file_tags_tag_mount_file` 사용과 공유 버퍼 상한, 없는 Tag가 있으면 항목을 읽지 않는지 확인한다.
