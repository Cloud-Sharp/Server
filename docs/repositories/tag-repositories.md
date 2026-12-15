# Tag Repository

Tag 유즈케이스(TG-01~08)에 필요한 PostgreSQL 저장소 계약이다. Tag 목록·조회와 잠금 조회, 이름 점유 확인, Tag 변경 등록, 파일 연결의 조회·변경과 일괄 제거·이동, 자동 태그(TG-08)가 붙일 Tag 조회를 다룬다. 파일 응답의 태그 표시(RP-38)와 검색의 태그 조건(RP-47)도 같은 테이블을 읽지만, 각각 [File Repository](file-repositories.md#저장소-계약)와 [Content Repository](content-repositories.md#저장소-계약)에 있다. [Tag 유즈케이스](../use-cases/tag-use-cases.md#core-구현-계약) · [Tag 테이블](../../.llm/database/content.md#tags) · [공통 Repository 계약](persistence-repositories.md#공통-계약)

Core 포트와 TG-01~07 유즈케이스는 있고, 유즈케이스는 API DI에 등록되어 있다. `tags`·`file_tags`의 EF 매핑과 `tag_status_t` enum 매핑도 있다. RP-48~52, RP-54, RP-57의 reader는 Infrastructure에 구현했고 `AddPostgreSqlPersistence`에 scoped로 등록했으므로 TG-01·02가 사용할 수 있다. RP-53·55·56 writer는 아직 모든 메서드가 `NotImplementedException`인 스켈레톤이며 DI에 등록하지 않았다. 따라서 writer가 필요한 TG-03~07은 여전히 `DEPENDENCY_UNAVAILABLE`을 반환한다. TG-08은 FA-02 안의 단계라서 RP-53~55 writer와 FileAnalysis 저장소·Outbox와 함께 연결한다. Tag endpoint와 기존 DB용 migration도 남아 있다. [스켈레톤 규칙](../../src/CloudSharp.Infrastructure/Persistence/Repositories/README.md#skeletons)

## 유즈케이스별 포트

| 유즈케이스 | 트랜잭션·잠금 | 포트 호출 순서 |
|---|---|---|
| TG-01 목록 | 없음 | RP-48 |
| TG-02 상세 | 없음 | RP-49 |
| TG-03 생성 | 쓰기 트랜잭션. Space 행은 잠그지 않음 | RP-08 → RP-52 → RP-53 `AddAsync` → 저장 |
| TG-04 이름·색상 변경 | 쓰기 트랜잭션, Tag 행 잠금 | RP-08 → RP-50 → 바뀐 값이 없으면 끝 → 이름이 바뀌면 RP-52 → RP-53 `UpdateAsync` → 저장 |
| TG-05 삭제 | 쓰기 트랜잭션, Tag 행 잠금 | RP-08 → RP-50 → RP-53 `UpdateAsync` → RP-56 `RemoveByTagAsync` → 저장 |
| TG-06 병합 | 쓰기 트랜잭션, 대상·원본 Tag 행 잠금 | RP-08 → RP-50(대상과 원본) → 원본마다 RP-56 `MergeByTagAsync`와 RP-53 `UpdateAsync` → 자동 태그 키를 옮기면 저장 뒤 대상으로 RP-53 `UpdateAsync` → 저장 |
| TG-07 파일 태그 교체 | RP-29 공유, 요청 Tag 공유 잠금 | RP-29 → RP-12 → RP-36 → 부모가 있으면 RP-31 → RP-51 → RP-54 → 집합이 바뀌면 RP-55(빠진 연결 `UpdateAsync`, 새 연결 `AddAsync`)와 RP-37 `UpdateAsync` → 저장 → RP-38 |
| TG-08 자동 태그 | FA-02의 반영 트랜잭션, 자동 태그 Tag 잠금 | RP-57 키 조회 → 없으면 RP-57 이름 조회 → 키를 붙이면 RP-53 `UpdateAsync`, 새로 만들면 RP-53 `AddAsync`·저장·RP-57 키 재조회 → RP-54 → 연결이 없으면 RP-55 `AddAsync`와 RP-37 `UpdateAsync` |

앞 단계에서 끝나는 경우는 다음과 같다.

- TG-02는 Tag가 없거나, 다른 Space의 Tag거나, `DELETED`이면 404다.
- TG-03~06은 RP-08로 다시 읽은 Space가 `ARCHIVED`이면 409 `SPACE_ARCHIVED`, `ACTIVE`가 아니면 404로 끝나고 Tag 포트를 부르지 않는다. TG-04~06은 RP-50의 Tag가 없거나 `DELETED`이면 404, 버전이 `If-Match`와 다르면 412다.
- TG-07은 범위 확인(409·404), 파일(404), 파일 버전(412), 파일과 조상의 상태(409), 요청한 Tag(404) 순서로 끝날 수 있다. 연결 집합이 같으면 저장하지 않고 RP-38만 읽어 응답한다.
- TG-08은 키 Tag가 `DELETED`이거나, 같은 이름의 Tag에 다른 그룹의 키가 있거나, 파일에 이미 그 연결이 있으면 바꾸지 않고 끝난다. `TagCreated`·`FileTagsChanged`는 Outbox writer가 기록하고, 마지막 저장은 FA-02가 한다.

RP-08·12·29·31·36·37·38은 다른 문서의 계약을 그대로 쓴다. TG-08의 파일은 FA-02가 RP-39의 내부 ID 조회로 읽어 넘긴다. [이 문서 밖의 포트](#이-문서-밖의-포트)

## 저장소 계약

| ID    | 작업·Core 포트                                                                                                                                     | 주요 호출 경로·입력                                                                              | 결과와 계약                                                                                                                                                              | 현황             |
| ----- | ---------------------------------------------------------------------------------------------------------------------------------------------- | ---------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------- | -------------- |
| RP-48 | Tag 목록 조회 · [ITagListReader](../../src/CloudSharp.Core/Abstractions/Persistence/Tags/ITagListReader.cs)                                        | TG-01 · Space 내부 ID, cursor, 한도(1~100), 정렬(`NAME`·`CREATED_AT`)과 방향                      | Space의 `ACTIVE` Tag를 행 잠금 없이 [목록 정렬](#조회)대로 한 페이지 읽어 `TagReadPage`로 반환한다. 다음 항목이 없으면 `NextCursor`는 `null`이다. 형식이 틀렸거나 요청한 정렬과 맞지 않는 cursor는 `CURSOR_INVALID`다.      | 구현 · scoped 등록 |
| RP-49 | Tag 조회 · [ITagReader](../../src/CloudSharp.Core/Abstractions/Persistence/Tags/ITagReader.cs) `ReadAsync`                                       | TG-02 · Space 내부 ID, Tag PublicId                                                        | 행 잠금 없이 `Tag` 독립 snapshot을 읽는다. 지정 Space에 없으면 `null`이다. 상태로 거르지 않으므로 `DELETED` Tag도 반환하며, 404는 UseCase가 판단한다.                                                       | 구현 · scoped 등록 |
| RP-50 | Tag 행 잠금 조회 · [ITagReader](../../src/CloudSharp.Core/Abstractions/Persistence/Tags/ITagReader.cs) `ReadForUpdateAsync`                         | TG-04·05(Tag 하나), TG-06(대상과 원본) · 활성 트랜잭션, Space 내부 ID, Tag PublicId 집합                  | 지정 Space의 Tag를 내부 ID 순서로 `FOR NO KEY UPDATE` 잠금을 걸어 읽는다. 없거나 범위 밖인 PublicId는 결과에서 빠진다. 상태로 거르지 않는다.                                                                 | 구현 · scoped 등록 |
| RP-51 | 활성 Tag 공유 잠금 조회 · [ITagReader](../../src/CloudSharp.Core/Abstractions/Persistence/Tags/ITagReader.cs) `ReadActiveForShareAsync`                | TG-07 · 활성 트랜잭션, Space 내부 ID, Tag PublicId 집합                                            | 지정 Space의 `ACTIVE` Tag를 내부 ID 순서로 `FOR SHARE` 잠금을 걸어 읽는다. 없거나, 범위 밖이거나, `DELETED`인 Tag는 결과에서 빠진다. 삭제·병합이 먼저 잠갔으면 그 커밋을 기다린 뒤 바뀐 상태로 다시 거른다.                         | 구현 · scoped 등록 |
| RP-52 | 이름 점유 확인 · [ITagNameConflictReader](../../src/CloudSharp.Core/Abstractions/Persistence/Tags/ITagNameConflictReader.cs)                         | TG-03·04 · Space 내부 ID, 비교 이름, 제외할 Tag 내부 ID                                             | 같은 Space의 `ACTIVE` Tag 중 비교 이름이 같은 Tag가 있으면 `true`다. 제외할 Tag는 변경 중인 Tag 자신이다. 사전 확인일 뿐이며, 최종 판정은 `ux_tags_space_name`이 한다.                                          | 구현 · scoped 등록 |
| RP-53 | Tag 변경 등록 · [ITagWriter](../../src/CloudSharp.Core/Abstractions/Persistence/Tags/ITagWriter.cs)                                                | TG-03·08(`AddAsync`), TG-04·05·06·08(`UpdateAsync`) · 새 `Tag`, 또는 변경한 `Tag`와 조회 때 관찰한 버전 | `AddAsync`는 `tags` 행을 등록한다. `UpdateAsync`는 관찰한 버전을 EF 동시성 원본 값으로 둔 변경을 등록하며, 자동 태그 키만 바뀌어 버전이 그대로인 Tag에도 같은 규칙으로 버전을 검사한다. 저장은 UseCase가 Unit of Work에 요청한다.         | 후속 · 스켈레톤      |
| RP-54 | 파일 연결 조회 · [IFileTagReader](../../src/CloudSharp.Core/Abstractions/Persistence/Tags/IFileTagReader.cs)                                         | TG-07·08 · 파일 내부 ID                                                                      | 그 파일의 삭제되지 않은 연결을 `FileTag` 독립 snapshot으로 반환한다. Tag 상태로 거르지 않는다. 삭제·병합이 연결을 함께 정리하므로, 삭제되지 않은 연결은 `ACTIVE` Tag만 가리킨다.                                               | 구현 · scoped 등록 |
| RP-55 | 연결 변경 등록 · [IFileTagWriter](../../src/CloudSharp.Core/Abstractions/Persistence/Tags/IFileTagWriter.cs) `AddAsync`·`UpdateAsync`                | TG-07·08(`AddAsync`), TG-07(`UpdateAsync`) · 활성 트랜잭션, 새 연결 또는 `deleted_at`을 기록한 연결       | 연결 행의 추가와 제거(`deleted_at`)를 등록한다. 연결에는 버전이 없으며, 같은 파일의 동시 변경은 함께 저장하는 파일 버전(RP-37)이 막는다.                                                                            | 후속 · 스켈레톤      |
| RP-56 | 연결 일괄 제거·이동 · [IFileTagWriter](../../src/CloudSharp.Core/Abstractions/Persistence/Tags/IFileTagWriter.cs) `RemoveByTagAsync`·`MergeByTagAsync` | TG-05(`RemoveByTagAsync`), TG-06(`MergeByTagAsync`) · 활성 트랜잭션, Tag 내부 ID(원본·대상), 삭제 시각   | Tag 하나의 삭제되지 않은 연결을 집합 갱신으로 제거한다. 또는 대상 Tag로 옮기고, 같은 파일에 대상 연결이 이미 있는 원본 연결은 제거한다. 옮긴 연결의 생성자와 시각은 그대로다. 변경을 등록하지 않고 현재 트랜잭션에서 바로 실행하며, 연결된 파일의 버전은 바꾸지 않는다.        | 후속 · 스켈레톤      |
| RP-57 | 자동 태그 Tag 조회 · [IFileAnalysisAutoTagReader](../../src/CloudSharp.Core/Abstractions/Persistence/FileAnalyses/IFileAnalysisAutoTagReader.cs)     | TG-08(FA-02) · 활성 트랜잭션, Space 내부 ID, 자동 태그 키나 비교 이름                                      | `FindByKeyForShareAsync`는 그 키를 가진 Tag를 상태와 관계없이 `FOR SHARE`로 읽는다. `FindActiveByNameForUpdateAsync`는 비교 이름이 같은 `ACTIVE` Tag를 `FOR NO KEY UPDATE`로 읽는다. 없으면 `null`이다. | 구현 · scoped 등록 |

## 잠금과 트랜잭션

- **트랜잭션 요구.** 잠금 조회(RP-50·51·57)와 쓰기(RP-53·55·56)는 활성 트랜잭션이 없으면 `InvalidOperationException`을 던진다. Tag 유즈케이스가 이를 programmer error로 정했다. RP-48·49·52·54는 트랜잭션을 요구하지 않으며, 트랜잭션 안에서 부르면 같은 연결에서 실행된다.
- **잠금 순서.** 여러 Tag를 잠그는 RP-50·51은 내부 ID 순서로 잠근다. 그래서 같은 Tag들을 다루는 병합·교체·자동 적용끼리 교착되지 않는다. TG-07은 Mount(RP-29) → Tag(RP-51) 순서로 잠그고, 파일은 버전으로 확인한다. [Tag 동시성](../use-cases/tag-use-cases.md#동시성)
- **모드.** 삭제·병합의 `FOR NO KEY UPDATE`(RP-50)는 연결 추가의 `FOR SHARE`(RP-51·57)와 충돌한다. 그래서 삭제·병합과 연결 추가는 차례로 실행되고, `DELETED` Tag에 삭제되지 않은 연결이 남지 않는다. 외래 키 확인의 `FOR KEY SHARE`는 Tag 상태를 보지 않으므로 이 잠금을 대신하지 못한다.
- **자동 태그 키.** 키는 Tag 버전에 들어가지 않아 낙관적 동시성으로 지킬 수 없다. 그래서 Tag 행을 바꾸는 TG-04~06은 RP-50, TG-08의 키 붙이기는 RP-57의 `FOR NO KEY UPDATE`로 읽는다. 늦은 쪽이 최신 행을 읽으므로 키가 이전 값으로 덮어써지지 않는다.
- **구현.** 잠금 절은 EF LINQ로 표현할 수 없다. 그래서 RP-50·51·57은 `ORDER BY id`와 잠금 절을 담은 SQL을 직접 쓰고, 결과를 [TagEntity](../../src/CloudSharp.Infrastructure/Persistence/Entities/TagEntity.cs)의 `ToDomain()`으로 복원한다. EF의 `FromSql`을 쓰면 LINQ 연산자를 덧붙이지 않는다. 덧붙이면 EF가 SQL을 하위 쿼리로 감싸므로, 잠금 절과 순서를 의도대로 유지하기 어렵다.

## 조회

- **목록(RP-48).** `space_id`와 `status = 'ACTIVE'`로 거른다. `NAME`은 비교 이름, `CREATED_AT`은 생성 시각으로 정렬하고, 같은 값은 PublicId에 같은 방향을 적용한다.
  - `NAME`은 활성 이름 부분 유일 인덱스 `ux_tags_space_name`을 쓴다([기본값 5](#저장소-기본값)). `ACTIVE` Tag끼리는 비교 이름이 유일하므로 PublicId까지 비교할 일이 없다.
  - `CREATED_AT`은 기본 정렬이며 [기본값 2](#저장소-기본값)의 `idx_tags_space_status_created`를 쓴다. 같은 시각의 Tag는 PublicId로 순서를 정하므로 cursor도 `(created_at, public_id)`를 함께 비교한다.
  - cursor 조건은 정렬 값과 PublicId의 행 값 비교다. 오름차순은 `>`, 내림차순은 `<`를 쓴다. PostgreSQL이 이 조건을 인덱스 범위 조건으로 쓰므로 cursor 위치와 관계없이 경계부터 한 페이지만 읽는다([기본값 4](#저장소-기본값)).
  - cursor는 정렬 값과 PublicId를 담은 저장 계층 위치 토큰이다. 요청자·route·`sort`·`direction`에 묶어 서명하는 일은 API의 [PageCursor](../../src/CloudSharp.Api/Contracts/Paging/PageCursor.cs)가 맡으므로, 저장소는 토큰 형식과 요청한 정렬에 맞는지만 확인한다. RP-43처럼 `limit + 1`번째 행이 있을 때만 다음 cursor를 발급한다. 토큰 형식은 [기본값 1](#저장소-기본값)이다.
- **단건(RP-49).** 공용 `ExecuteReadAsync`와 `AsNoTracking`으로 `ux_tags_public_id`에서 찾고, `space_id`가 다르면 `null`이다.
- **이름(RP-52).** `space_id`, `normalized_name`, `status = 'ACTIVE'`, 제외할 ID로 찾으며 `ux_tags_space_name`과 같은 조건이다. 비교 이름은 Core가 trim과 `ToUpperInvariant`로 만들어 넘기므로 저장소는 다시 바꾸지 않는다.
- **연결(RP-54).** `file_id`와 `deleted_at IS NULL`로 읽으며 `ux_file_tags_file_tag_live`를 쓴다. [FileTagEntity](../../src/CloudSharp.Infrastructure/Persistence/Entities/FileTagEntity.cs)의 `ToDomain()`으로 복원한다.
- **자동 태그(RP-57).** 키 조회는 `ux_tags_space_auto_tag_key`, 이름 조회는 `ux_tags_space_name`을 쓴다. 키 조회는 상태로 거르지 않으므로 그룹을 끈 `DELETED` Tag도 반환한다. [Tag 기본값 12](../use-cases/tag-use-cases.md#태그-기본값)
- **같은 기준.** RP-38의 태그 표시와 RP-47의 태그 조건도 "삭제되지 않은 연결이 `ACTIVE` Tag를 가리킴"을 붙어 있음으로 본다. 사용자가 붙인 연결과 자동으로 붙인 연결은 구분하지 않는다.

## 저장

- **Tag 추가(RP-53 `AddAsync`).** `TagEntity.FromDomain`으로 행을 등록한다. DB가 만든 내부 ID는 입력 `Tag`에 다시 쓰지 않는다. TG-03 응답에는 내부 ID가 필요 없다. TG-08은 시스템 Tag를 저장한 뒤 RP-57 키 조회로 다시 읽어 내부 ID를 얻는다.
- **Tag 변경(RP-53 `UpdateAsync`).** RP-35·37처럼 같은 ID의 추적 엔티티가 있으면 재사용하고, 없으면 매핑해 갱신 대상으로 등록한다. 관찰한 버전을 원본 값으로 두며, 바뀐 값이 없거나 자동 태그 키만 바뀌어도 버전 열을 갱신 대상으로 두어 저장할 때 버전을 검사한다.
  - TG-06이 원본의 키를 대상으로 옮길 때는 `ux_tags_space_auto_tag_key` 때문에 원본의 키를 비운 변경을 먼저 저장한 뒤 대상의 변경을 등록한다. 그래서 한 트랜잭션에서 저장을 두 번 하며, 저장한 뒤 다시 갱신할 수 있어야 한다.
- **연결 추가·제거(RP-55).** `FileTagEntity.FromDomain`으로 추가하고, 제거는 `UpdateFrom`으로 `deleted_at`을 기록한다. 연결 행에는 버전이 없으므로 동시성 원본 값을 두지 않는다.
- **일괄 제거·이동(RP-56).** Tag 유즈케이스가 정한 대로 연결을 도메인 객체로 읽지 않고 Tag 내부 ID 기준의 집합 갱신으로 처리한다.
  - `RemoveByTagAsync`는 그 Tag의 삭제되지 않은 연결에 `deleted_at`을 기록하며, `idx_file_tags_tag_mount_file`을 쓴다.
  - `MergeByTagAsync`는 같은 파일에 대상 연결이 있는 원본 연결을 먼저 제거하고, 남은 원본 연결을 대상으로 옮긴다. 옮길 때는 [기본값 3](#저장소-기본값)대로 `tag_id`만 바꾼다. 순서를 바꾸면 `ux_file_tags_file_tag_live`에 걸린다. 원본이 여럿이면 UseCase가 내부 ID 순서로 하나씩 부르므로, 두 원본이 같은 파일에 붙어 있으면 두 번째 원본의 연결은 제거된다.
  - 두 메서드는 EF 변경 추적 밖에서 현재 트랜잭션에 바로 실행하므로 Unit of Work의 저장 오류 변환을 거치지 않는다. 설계상 유일성 위반이 생기지 않으며, 생기면 내부 오류로 호출자에게 전파한다.
  - 한 문장으로 처리하므로 연결 수에 비례해 트랜잭션과 Tag 행 잠금이 길어진다. [큰 Tag의 삭제·병합](../use-cases/tag-use-cases.md#추가로-정할-항목)은 아직 정하지 않았다.
- **저장 오류.** Unit of Work는 다음 유일성 위반을 바꾼다. 버전 충돌은 `PRECONDITION_FAILED`다. 그 밖의 FK·CHECK 위반은 내부 제약 실패로 남는다.

| 위반 | 오류 | 쓰는 유즈케이스의 처리 |
|---|---|---|
| `ux_tags_space_name` | `TAG_NAME_CONFLICT` | TG-03·04는 409, TG-08은 반영 재시도 |
| `ux_tags_space_auto_tag_key` | `TAG_AUTO_TAG_KEY_CONFLICT` | TG-08은 반영 재시도 |
| `ux_file_tags_file_tag_live` | `FILE_TAG_CONFLICT` | TG-07은 412, TG-08은 반영 재시도 |

## 이 문서 밖의 포트

Tag 유즈케이스가 쓰지만 다른 문서나 후속 구현이 계약을 정하는 포트다.

| 포트 | 쓰는 유즈케이스 | 계약을 정하는 곳 | 현황 |
|---|---|---|---|
| RP-08 `ISpaceRepository` | TG-03~06(Space 상태 재확인, 잠그지 않음) | [Space Repository](space-repositories.md#저장소-계약) | 구현 |
| RP-12 `ISpaceAuthorizationReader`, RP-29 `IContentTreeLock`, RP-31 `IFolderAncestryReader` | TG-07(Mount 범위와 조상 확인) | [Space Repository](space-repositories.md#저장소-계약) · [Folder Repository](folder-repositories.md#저장소-계약) | 구현 |
| RP-36 `IFileReader`, RP-37 `IFileWriter` | TG-07(파일 조회와 버전), TG-08(RP-37) | [File Repository](file-repositories.md#저장소-계약) | 구현 |
| RP-38 `IFileAnnotationReader` | TG-07(응답의 `tags`) | [File Repository](file-repositories.md#저장소-계약) | 빈 사전 반환 · 태그 projection 후속 |
| RP-39 `IFileAccessReader` | TG-08(FA-02가 내부 ID로 파일과 Space·Mount 상태를 읽음) | [File Repository](file-repositories.md#저장소-계약) | 구현 |
| `ITagCreatedEventWriter`, `IFileTagsChangedEventWriter` | TG-08. TG-03~07의 이벤트도 Outbox를 구현할 때 더한다 | Outbox(P1-07) | 구현 없음 |
| Space·Mount 인가 서비스(RP-12, RP-23·12) | TG-01~06은 [Space 인가 필터](../../src/CloudSharp.Api/Endpoints/Spaces/SpaceAuthorizationFilter.cs), TG-07은 [Mount 인가 필터](../../src/CloudSharp.Api/Endpoints/Mounts/MountAuthorizationFilter.cs)가 유즈케이스 전에 호출 | [Space Repository](space-repositories.md#저장소-계약) · [Mount Repository](mount-repositories.md#저장-선행-조건과-트랜잭션) | 구현 · endpoint와 함께 연결 |
| 멱등 저장소 `IIdempotencyStore` | TG-03(endpoint 필터) | [Idempotency-Key 사용법](../../src/CloudSharp.Api/README.md#idempotency-key) | 구현 |

영구 삭제한 파일의 연결은 휴지통 정리(TR-09)가 hard delete하고, Space 삭제 흐름이 `file_tags`·`tags`를 지운다. 둘 다 Tag 포트가 아닌 각 흐름의 정리 포트가 맡는다.

## 저장소 기본값

Tag 유즈케이스와 `.llm` 설계가 정하지 않았거나, SQL 측정으로 바꾼 저장소 동작이다. 모두 확정했다. `CREATED_AT` 정렬 인덱스는 Tag 유즈케이스가 Repository 설계에 맡긴 항목이다. 기본값 2·4·5는 `.llm/database/content.md`에 반영했다.

| # | 항목 | 결정 | 고르지 않은 대안 |
|---|---|---|---|
| 1 | cursor 토큰 형식 | RP-48 전용 위치 토큰을 `Repositories/Tags/`에 둔다. 버전, 정렬 값(`NAME`은 비교 이름, `CREATED_AT`은 생성 시각), PublicId를 담는다. 값의 종류가 요청한 정렬과 맞지 않으면 `CURSOR_INVALID`다. 공용 `KeysetCursor`는 그대로 둔다. [Content 기본값 1](content-repositories.md#저장소-기본값)과 같은 규칙이다. | (a) `KeysetCursor`에 문자열 정렬 값을 더해 공용으로 쓴다. 시각만 쓰는 다른 목록 reader의 형식 검사와 테스트까지 함께 바뀐다. (b) Content 전용 토큰을 공용으로 올려 함께 쓴다. Tag에는 필요 없는 그룹·일치 단계 필드가 딸려 온다. |
| 2 | `CREATED_AT` 목록 인덱스 | `tags`에 `idx_tags_space_status_created` `(space_id, status, created_at, public_id)`를 더한다. 기본 정렬이라 대부분의 첫 페이지가 이 순서다. `created_at`은 바뀌지 않고 Tag 쓰기는 드물어서 쓰기 비용이 작다. 이름 정렬은 별도 인덱스 없이 `ux_tags_space_name`을 쓴다(기본값 5). | 인덱스 없이 Space의 `ACTIVE` Tag를 모두 읽어 정렬한다. Tag가 적은 동안은 충분하지만, Space당 Tag 수에는 상한이 없다. |
| 3 | 연결 이동 방식 | 겹치는 원본 연결을 제거한 뒤, 남은 원본 연결의 `tag_id`만 대상으로 바꾼다. 행과 생성자·시각이 그대로 남는다. | 원본 연결을 모두 제거하고 대상 연결을 새로 넣으며 생성자와 시각을 복사한다. 옮긴 수만큼 제거된 행이 더 쌓인다. |
| 4 | 목록 cursor 조건 | 정렬 값과 PublicId를 행 값으로 비교한다. `CREATED_AT` 내림차순이면 `(created_at, public_id) < (@t, @id)`다. EF에서는 Npgsql의 `EF.Functions.LessThan`·`GreaterThan`에 `ValueTuple.Create(...)` 두 개를 넘긴다. PostgreSQL이 이 조건을 인덱스 범위 조건으로 써서 경계부터 한 페이지만 읽는다. Tag 2만 개인 Space의 중간·깊은 페이지가 1,179~8,788 버퍼에서 18~107 버퍼가 되었다. [Tag 포트 SQL 벤치마크](../../benchmarks/sql/README.md#tag-포트) | (a) `a < x OR (a = x AND b < y)`로 펼친다. 인덱스 범위 조건이 되지 못해 Index Cond가 `space_id`·`status`에 그치고, cursor 앞의 행을 모두 heap에서 읽어 필터로 버린다. (b) (a)에 `a <= x`를 중복해서 더한다. 범위는 생기지만 플래너가 Bitmap 스캔 뒤 정렬을 고를 수 있다(깊은 페이지 118 버퍼). |
| 5 | `NAME` 목록 인덱스 | 활성 이름 부분 유일 인덱스 `ux_tags_space_name`을 쓰고, `idx_tags_space_status_name` `(space_id, status, normalized_name)`은 두지 않는다. `NAME` 목록과 RP-52·57의 이름 조회가 모두 `status = 'ACTIVE'`를 리터럴로 걸러 플래너가 부분 인덱스를 고른다. 이미 만든 DB에서는 [인덱스 제거 SQL](../../ops/migrations/drop_tag_status_name_index.sql)로 지운다. | 인덱스를 남긴다. 지워도 어떤 reader의 계획과 버퍼도 바뀌지 않았고, Tag 생성·이름 변경·삭제마다 갱신되며 Tag 12만 행에서 7.8 MB를 차지한다. |

## 선행 변경

- **저장 오류 변환.** Tag 유즈케이스가 정한 세 유일성 위반의 변환을 [EfCoreUnitOfWork](../../src/CloudSharp.Infrastructure/Persistence/Transactions/EfCoreUnitOfWork.cs)에 더하고 [저장 오류 변환](../../src/CloudSharp.Infrastructure/Persistence/Transactions/README.md#저장-오류-변환) 표에도 적는다. 오류 코드는 Core에 이미 있다. [Tag 선행 변경](../use-cases/tag-use-cases.md#선행-변경)
- **스키마.** `tags`·`file_tags`의 EF 엔티티·Configuration과 `tag_status_t` 매핑은 있다. 기본값 2의 `idx_tags_space_status_created`를 [TagConfiguration](../../src/CloudSharp.Infrastructure/Persistence/Configurations/TagConfiguration.cs)과 [기존 DB용 SQL](../../ops/migrations/add_listing_indexes.sql)에 반영했다. 기본값 5대로 `idx_tags_space_status_name`을 TagConfiguration에서 뺐고, 그 인덱스가 있는 DB용 [제거 SQL](../../ops/migrations/drop_tag_status_name_index.sql)을 더했다. 두 테이블 자체를 만드는 migration은 남아 있다. [목록 SQL 벤치마크](../../benchmarks/sql/README.md#목록-인덱스)
- **태그 표시.** TG-07은 저장한 뒤 RP-38로 응답의 태그를 읽는다. RP-38이 빈 사전을 반환하는 동안에는 저장한 태그가 응답과 FL-01에 나오지 않으므로, 늦어도 RP-54·55와 함께 RP-38의 태그 projection을 구현한다. [파일 분석과 태그 표시](../decisions/follow-up-use-cases.md#파일-분석과-태그-표시)
- **등록(reader 반영함).** RP-48~52, RP-54, RP-57 reader를 [AddPostgreSqlPersistence](../../src/CloudSharp.Infrastructure/Persistence/DbContext/PersistenceServiceCollectionExtensions.cs)에 scoped로 등록했다. RP-53·55·56 writer는 스켈레톤이므로 등록하지 않는다. 스켈레톤을 등록하면 `DEPENDENCY_UNAVAILABLE` 결과가 예외로 바뀐다. RP-08·12·29·31·36~39, Unit of Work, 실행기, `IClock`은 이미 등록되어 있다. 유즈케이스별 reader 등록 상태와 더 필요한 포트는 다음과 같다.
  - TG-01: RP-48(등록함)
  - TG-02: `ITagReader`(등록함)
  - TG-03: RP-52(등록함)·53
  - TG-04: `ITagReader`·RP-52(등록함), RP-53
  - TG-05·06: `ITagReader`(등록함), RP-53, `IFileTagWriter`
  - TG-07: `ITagReader`·RP-54(등록함), `IFileTagWriter`과 RP-38의 태그 projection
  - TG-08: RP-57(등록함)과 RP-53~55. FA-02의 FileAnalysis 저장소·Outbox writer와 함께 연결한다(P3-09).
- **설계 문서(반영함).** 기본값 2·3·5를 [콘텐츠 테이블](../../.llm/database/content.md#tags)의 `tags` 인덱스와 `file_tags` 병합 설명에 반영했고, 기본값 4의 cursor 조건도 `tags` 인덱스 설명에 적었다. [Tag 유즈케이스](../use-cases/tag-use-cases.md#선행-변경)의 스키마 항목과 병합의 연결 이동에도 반영했다.

## 정할 것

Tag 유즈케이스의 [추가로 정할 항목](../use-cases/tag-use-cases.md#추가로-정할-항목) 중 다음이 저장소 구현에 영향을 준다.

- **큰 Tag의 삭제·병합.** RP-56의 집합 갱신 한 문장이 수십만 연결에서 걸리는 시간을 P2-08 벤치마크로 재고, 길면 Worker batch로 나눌지 정한다.
- **연결과 Tag의 보존 기간.** RP-55·56은 연결을 지우지 않고 `deleted_at`만 기록하므로 행이 쌓인다. 정리 시점을 정하면 그 정리 포트를 더한다.
- **Space당 Tag 수.** 상한이 없다. 기본값 2·4를 적용한 뒤 Tag 2만 개에서 잰 RP-48의 한 페이지 비용은 cursor 위치와 관계없이 첫 페이지와 같았다.

## 검증 기준

PostgreSQL 통합 테스트로 다음을 확인한다.

- **목록.** `ACTIVE` Tag만 나오고 다른 Space의 Tag는 나오지 않는다. 두 정렬과 두 방향, 같은 생성 시각의 PublicId tie-breaker, `limit` 경계를 확인한다. 페이지 사이에 추가·삭제·병합·이름 변경이 있어도 이어서 읽고, 마지막 페이지의 `NextCursor`는 `null`이다. 형식이 틀린 cursor와 다른 정렬의 cursor는 `CURSOR_INVALID`다.
- **조회.** RP-49는 `DELETED` Tag도 반환하고, 다른 Space의 PublicId는 `null`이다. 자동 태그 키, 생성자 없음, 버전과 시각을 그대로 복원한다.
- **잠금.** 트랜잭션 밖에서 부른 잠금 조회와 쓰기는 예외다. RP-50이 잡은 Tag를 RP-51은 커밋까지 기다리고, 그 사이 삭제가 커밋되면 결과에서 뺀다. RP-50은 `DELETED` Tag도 반환한다. 겹치는 Tag 집합을 서로 다른 요청 순서로 잠가도 교착되지 않는다.
- **이름.** `ACTIVE` Tag끼리만 충돌하고, 제외할 Tag는 빠지며, `DELETED` Tag의 이름은 비어 있다. 같은 이름의 동시 생성은 하나만 저장되고 나머지는 `TAG_NAME_CONFLICT`다.
- **변경.** 저장 전에는 DB에 반영되지 않는다. 오래된 버전은 `PRECONDITION_FAILED`다. 키만 바꾼 갱신은 버전을 올리지 않지만 버전을 검사한다. 병합의 키 이동은 원본을 먼저 저장해 유일성 위반 없이 끝난다. 같은 키의 동시 생성은 하나만 저장되고 나머지는 `TAG_AUTO_TAG_KEY_CONFLICT`다.
- **연결.** RP-54는 그 파일의 삭제되지 않은 연결만 반환한다. 같은 연결의 동시 추가는 `FILE_TAG_CONFLICT`다. 제거한 연결은 `deleted_at`이 기록되고 행이 남는다.
- **일괄.** `RemoveByTagAsync`는 그 Tag의 삭제되지 않은 연결만 제거한다. `MergeByTagAsync`는 옮긴 연결의 생성자와 시각을 보존하고, 대상 연결이 있던 파일에서는 원본 연결만 제거한다. 두 원본이 같은 파일에 붙어 있어도 유일성 위반이 없다. 두 메서드 모두 파일 버전을 바꾸지 않으며, 롤백하면 연결이 모두 남는다.
- **자동 태그 조회.** 키 조회는 `DELETED` Tag도 반환하고, 이름 조회는 `ACTIVE` Tag만 반환한다. 키 조회가 잡은 Tag는 삭제·병합의 잠금과 충돌한다.

SQL 계획은 [sqlbench `tag-ports`](../../benchmarks/sql/README.md#tag-포트)가 고정한다. 각 reader가 쓰는 인덱스와 RP-48 cursor 페이지의 공유 버퍼 상한을 확인한다.
