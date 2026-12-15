# Tag 유즈케이스

CloudSharp Production v1에서 Space의 태그 정의를 관리하고 파일에 태그를 연결하는 유즈케이스를 다룬다. 태그 정의의 목록·상세·생성·수정·삭제·병합, 파일의 태그 전체 교체, Magika가 판별한 파일 유형으로 태그를 자동으로 붙이는 적용이 대상이다. 사용자가 붙인 태그와 자동으로 붙인 태그는 구분하지 않고 같은 일반 태그로 다룬다. 파일 상세·목록·검색에서 태그를 표시하고 태그로 거르는 규칙은 [File 유즈케이스](file-use-cases.md#목록-항목)와 [Content 유즈케이스](content-use-cases.md#일치-규칙)가 맡으며, 이 문서는 그 데이터를 만드는 쪽을 다룬다. 설계는 Seafile 13.0의 태그와 비교해 정했다([Seafile 비교](#seafile-비교)). [Tag 도메인 설계](../../.llm/domains/tag.md) · [휴지통·태그 API 설계](../../.llm/api/trash-tags.md#4-tag) · [콘텐츠 테이블](../../.llm/database/content.md#tags) · [권한 계약](../../contracts/permissions/README.md#휴지통태그공유-endpoint) · [Tag 도메인 코드](../../src/CloudSharp.Core/Domain/Tags/Tag.cs)

현재 Core에는 이 문서에 맞춘 도메인 모델과 테스트가 있다. `Tag`는 이름·색상 동시 변경, 병합, 자동 태그 키를 가진 시스템 생성과 기존 Tag의 키 붙이기를 지원하고, `FileTag`는 출처 없는 연결이며, `File.MarkTagsChanged`가 있다. 파일 응답의 `FileTagDto`와 태그 표시 규칙(`FileUseCaseSupport.ProjectTags`), 분석 결과와 태그를 함께 읽는 `IFileAnnotationReader` 포트도 있다. TG-01~07 유즈케이스와 포트(`ITagReader`·`ITagListReader`·`ITagNameConflictReader`·`ITagWriter`·`IFileTagReader`·`IFileTagWriter`)는 구현되어 API DI에 등록되어 있다. Infrastructure에 `tags`·`file_tags`의 EF 매핑이 있다. Tag 저장소와 endpoint, 기존 DB용 migration, `IFileAnnotationReader`의 태그 조회, Magika 연동은 남아 있다. TG-08은 FA-02가 받는 포트와 FA-02 테스트만 있고 구현은 없다. 아래 계약을 구현 기준으로 삼는다. `.llm` 설계가 정하지 않았던 동작은 [태그 기본값](#태그-기본값)에서 정했고, 본문에서는 해당 규칙 뒤에 "(기본값 N)"을 붙였다. 아직 정하지 않은 것은 [추가로 정할 항목](#추가로-정할-항목)에 있다.

## 공통 규칙

- `S`는 `/api/v2/spaces/{spacePublicId}`, `T`는 `S/tags/{tagPublicId}`, `M`은 `S/mounts/{mountPublicId}`, `F`는 `M/files/{filePublicId}`다. 행위자는 활성 계정의 Session 사용자다. 설계상 MCP도 태그 목록(`metadata:read`)과 파일 태그 교체(`files:write`)에 허용되지만 연결은 후속 작업이다. 태그 정의의 상세·생성·수정·삭제·병합은 Session 전용이다.
- **태그 정의의 인가.** `S/tags`와 `T` 아래 경로는 `SpaceAuthorizationFilter`가 Space 권한을 확인하고, 유즈케이스는 `AuthorizedSpaceContext`를 받는다. 조회에는 `SPACE_VIEW`, 생성·수정·삭제·병합에는 `TAGS_MANAGE`가 필요하다. 권한 계약이 태그 경로를 "리소스 404"로 정했으므로, 관리 경로여도 권한 부족을 403이 아니라 미존재와 같은 404로 마스킹한다(`maskPermissionDenied: true`). 조회는 Space가 `ACTIVE`·`ARCHIVED`일 때, 변경은 `ACTIVE`일 때 허용한다.
- **파일 태그의 인가.** `PUT F/tags`는 `MountAuthorizationFilter`가 Mount 유효 권한 `FILES_READ`를 확인하고 Space 권한 `TAGS_MANAGE`를 함께 요구한다. `FILES_WRITE`는 요구하지 않으며 `TAGS_MANAGE`를 대신하지도 않는다. 둘 중 하나라도 없으면 404다. Space와 Mount가 모두 `ACTIVE`일 때만 허용한다. [Space와 Mount 권한](../security/permissions.md)
- **범위.** 태그 정의는 특정 Mount에 속하지 않고 Space의 모든 Mount가 함께 쓴다. 그래서 정의 조회는 Mount 권한과 관계없이 `SPACE_VIEW`로 허용하며, 보이는 것은 이름과 색상뿐이다. 이 때문에 PRIVATE Mount에서만 쓰는 태그 이름도 그 Mount를 볼 수 없는 멤버에게 보인다. Seafile처럼 Mount마다 태그를 따로 두지 않고 Space 범위를 유지하면서 받아들인 점이다. 태그가 붙은 파일은 요청자가 읽을 수 있는 Mount 안에서만 보인다.
- **소속.** Tag PublicId는 경로의 Space 안에서만 해석한다. 다른 Space의 Tag를 경로나 TG-06·07 본문에 넣으면 미존재와 같은 404다. 리소스 404는 code까지 같아야 하므로 외부 오류 코드는 `RESOURCE_NOT_FOUND`이고, 도메인 후보 코드 `TAG_NOT_FOUND`·`TAG_SPACE_MISMATCH`는 응답에 쓰지 않는다.
- **이름.** trim 후 1~30자다. 비교 이름은 trim한 이름의 `ToUpperInvariant` 결과로, 콘텐츠 이름과 같은 방식이다. 같은 Space의 `ACTIVE` Tag끼리 비교 이름이 같을 수 없으며, DB의 활성 이름 부분 유일 인덱스가 최종 판정한다. 시스템이 만든 Tag도 같은 규칙을 따른다. 삭제·병합된 Tag는 이름을 점유하지 않는다.
- **색상.** `#RRGGBB` 형식의 16진수다. 대소문자를 모두 받고 보낸 그대로 저장한다.
- **상태.** Tag는 `ACTIVE`에서 `DELETED`로만 바뀌며 되돌릴 수 없다. 병합된 원본 Tag도 `DELETED`가 된다.

| Tag 상태 | 목록(TG-01) | 상세·수정·삭제·병합(TG-02·04·05·06) | 파일 연결(TG-07·08) | 파일 표시·검색 |
|---|---|---|---|---|
| `ACTIVE` | 표시 | 허용 | 허용 | 표시하고 태그 조건에 일치 |
| `DELETED` | 표시하지 않음 | 404 (기본값 3) | TG-07은 404 (기본값 3), TG-08은 붙이지 않음. 자동 태그 키가 남은 Tag는 그 그룹을 끈다(기본값 12) | 표시하지 않고 일치하지 않음 |

마지막 열은 [File 유즈케이스](file-use-cases.md#목록-항목)와 [Content 유즈케이스](content-use-cases.md#일치-규칙)에서 정한 규칙이다.

- **자동 태그.** METADATA 분석이 [Magika](https://github.com/google/magika)로 판별한 파일 유형 그룹(`document`·`image`·`code` 등)을 태그로 붙인다(TG-08). 그룹에 맞는 Tag가 Space에 없으면 시스템이 만든다(기본값 2).
  - Tag는 이름이 아니라 자동 태그 키(`magika:{그룹}`)로 찾는다. 그래서 이름을 바꾼 Tag에도 계속 붙고, 키가 있는 Tag를 지우면 그 그룹의 자동 태그가 꺼진다(기본값 12). 키는 내부 값이라 응답에 나오지 않고 Tag 버전에도 들어가지 않는다.
  - 자동 태그도 사용자 태그와 같은 일반 태그다. 연결에 출처를 저장하거나 응답에 내보내지 않으며, 사용자는 TG-07로 자동 태그를 지우거나 바꿀 수 있다. 자동 적용은 태그를 더하기만 하고 지우지 않는다.
  - 연결과 Tag의 생성자는 만든 사용자다. 자동으로 붙인 연결과 시스템이 만든 Tag에는 생성자가 없다.
  - LLM 기반 AI 요약·태그(`AI_METADATA`)는 v1에서 뺐다.
- **연결 제거.** 연결을 없앨 때는 행을 지우지 않고 `deleted_at`을 기록한다(`file_tags` 설계와 `FileTag.Remove`). 표시·검색·유일성 검사는 삭제되지 않은 연결만 본다. 보존 기간은 [추가로 정할 항목](#추가로-정할-항목)에 있다.
- **파일 버전.** 파일의 태그 집합이 바뀌면(TG-07 교체, TG-08 자동 적용) 파일 버전과 `updatedAt`이 오른다(기본값 1). 그래서 TG-07의 `If-Match`는 파일 ETag로 대조하고, 태그가 바뀐 파일은 목록의 `UPDATED_AT` 정렬에서 위치가 바뀐다. Tag 이름·색상 변경, 삭제, 병합은 파일 버전을 바꾸지 않는다. [File 상세의 ETag](file-use-cases.md#조회)

## 유즈케이스 목록

| ID    | 유즈케이스         | API                            | 행위자·조건                                                                 | 성공 결과                                             |
| ----- | ------------- | ------------------------------ | ---------------------------------------------------------------------- | ------------------------------------------------- |
| TG-01 | 태그 목록 조회      | `GET S/tags`                   | `SPACE_VIEW`                                                           | 200, `items`, `nextCursor`                        |
| TG-02 | 태그 상세 조회      | `GET T`                        | `SPACE_VIEW`                                                           | 200, Tag와 ETag                                    |
| TG-03 | 태그 생성         | `POST S/tags`                  | `TAGS_MANAGE`, 활성 Space, `Idempotency-Key`                             | 201, Tag, `Location: T`, `ETag: "v1"`             |
| TG-04 | 태그 이름·색상 변경   | `PATCH T`                      | `TAGS_MANAGE`, 활성 Space, Tag `If-Match`                                | 200, 변경된 Tag와 ETag                                |
| TG-05 | 태그 삭제         | `DELETE T`                     | `TAGS_MANAGE`, 활성 Space, Tag `If-Match`                                | 204. Tag는 `DELETED`, 연결은 모두 제거                    |
| TG-06 | 태그 병합         | `POST T/merge` (기본값 9)         | `TAGS_MANAGE`, 활성 Space, 대상 Tag `If-Match`                             | 200, 대상 Tag와 ETag. 원본 Tag는 `DELETED`, 연결은 대상으로 이동 |
| TG-07 | 파일 태그 전체 교체   | `PUT F/tags`                   | Mount `FILES_READ`와 Space `TAGS_MANAGE`, 활성 Space·Mount, 파일 `If-Match` | 200, 파일의 태그와 파일 ETag                              |
| TG-08 | 자동 태그 적용 (내부) | 없음. `METADATA` 분석을 반영하는 Worker | 시스템                                                                    | 파일 유형 그룹의 Tag 연결. Tag가 없으면 생성                     |

API 설계가 태그의 추가·교체·제거 endpoint를 집합 전체 교체 하나로 합쳤으므로, Core에서도 TG-07 하나로 다룬다. 여러 파일에 한 번에 태그를 붙이는 기능은 [후속 기능](#후속-기능)으로 미뤘다. 구현은 기획서 로드맵에 맞춘다. TG-01~07은 search·tag(P2-08)와 함께, TG-08은 Magika 파일 유형 판별 adapter(P3-09)와 함께 진행한다.

## 태그 정의

### 조회 (TG-01·02)

- **항목.** API 설계의 Tag 리소스인 `tagPublicId`, `name`, `color`, `status`, `createdAt`, `updatedAt`을 반환한다. 내부 ID, 비교 이름, 생성자, 자동 태그 키, 버전은 담지 않는다. 목록 항목도 같은 필드이며, 공통 계약대로 항목 버전은 주지 않는다. 시스템이 만든 Tag도 같은 형식으로 나온다.
- **TG-01 목록.** `ACTIVE` Tag만 담는다(기본값 3). query는 `sort`(`NAME`·`CREATED_AT`, 기본 `CREATED_AT`), `direction`(`ASC`·`DESC`, 기본 `DESC`), `limit`, `cursor`다(기본값 4). `NAME`은 비교 이름으로 정렬하며, 정렬 값이 같으면 PublicId에 같은 방향을 적용한다. `direction`의 기본값은 정렬과 관계없이 공통 계약의 `DESC`이므로, 이름순으로 보여 줄 화면은 `sort=NAME&direction=ASC`를 보낸다. 태그별 파일 수는 담지 않는다.
- **페이지.** `limit`은 기본 50, 1~100이고, cursor는 [공통 cursor 계약](../../.llm/api/common-contract.md#7-cursor-pagination)을 따른다. 저장 계층이 정렬 값과 PublicId로 위치 토큰을 만들고, API가 요청자·route와 `sort`·`direction`에 묶어 서명한다. 그래서 다른 정렬에 재사용한 cursor는 400 `CURSOR_INVALID`다. 페이지 사이에 Tag가 추가·삭제·병합되거나 이름이 바뀌어도 keyset 기준으로 이어서 읽으며, 페이지마다 필터가 최신 권한을 다시 평가한다.
- **TG-02 상세.** Space 안의 `ACTIVE` Tag를 반환하고, 함께 읽은 Tag 버전으로 ETag를 만든다. 버전은 이름·색상·상태가 바뀔 때만 오르며, 자동 태그 키가 붙거나 옮겨질 때는 버전과 `updatedAt`이 그대로다(기본값 12). 없는 Tag, 다른 Space의 Tag, `DELETED` Tag는 404다(기본값 3).
- 조회에는 트랜잭션과 잠금을 쓰지 않는다.

### 생성 (TG-03)

1. **본문.** `name`과 `color`가 모두 필요하다. 이름(`TAG_NAME_INVALID`)과 색상(`TAG_INVALID_COLOR`) 형식은 트랜잭션 전에 검사하며 400 필드 오류로 나간다.
2. **처리 순서.** 트랜잭션에서 Space 상태를 다시 읽어 `ACTIVE`인지 확인한다. 보관 상태이면 409 `SPACE_ARCHIVED`, `DELETING`·`DELETED`이면 404다. 업로드 용량 예약이 Space 행을 자주 갱신하므로 Space 행은 잠그지 않는다. 같은 Space의 `ACTIVE` Tag 중 비교 이름이 같은 Tag가 있으면 409 `TAG_NAME_CONFLICT`다. 저장 시 활성 이름 유일성 위반도 같은 오류로 바꾼다.
3. **생성.** `Tag.Create`에 Space 내부 ID, 요청자 사용자 ID, 이름, 색상, `IClock.UtcNow`를 넘겨 `ACTIVE`, 버전 1의 Tag를 만든다. Tag 행과 멱등 완료 기록을 한 트랜잭션에 커밋한다. `TagCreated` 이벤트는 Outbox를 구현한 뒤 같은 트랜잭션에 기록한다.
4. **멱등.** `Idempotency-Key`는 요청자·메서드·`S/tags` 경로에 묶고, 지문은 미디어 타입·이름·색상으로 만든다. Space 필터가 멱등 필터보다 먼저 실행되므로 재생에도 최신 `TAGS_MANAGE`가 필요하다. 같은 입력의 완료 요청은 최초 201 본문·`Location`·ETag를 재생한다. 다른 입력은 409 `IDEMPOTENCY_KEY_REUSED`, 처리 중인 동일 요청은 409 `IDEMPOTENCY_REQUEST_IN_PROGRESS`다. [멱등 키 구현](../../src/CloudSharp.Api/README.md#idempotency-key)

### 수정 (TG-04)

1. **본문.** `name`, `color` 중 하나 이상이 필요하며 명시적 `null`은 400이다. 생략한 값은 유지한다.
2. **처리 순서.** Space 상태 재확인 → Tag를 행 잠금(`FOR NO KEY UPDATE`)과 함께 조회(404, `DELETED` 포함, 기본값 3) → `If-Match` 대조(412) → 변경 여부 판단 → 이름 충돌 확인 → 도메인 행위 → 저장 순서로 처리한다. 행 잠금은 버전 없이 바뀌는 자동 태그 키를 이전 snapshot으로 덮어쓰지 않기 위해서다([동시성](#동시성)).
3. **이름 충돌.** 자신을 뺀 같은 Space의 `ACTIVE` Tag와 비교 이름이 같으면 409 `TAG_NAME_CONFLICT`다. 그래서 대소문자만 바꾸는 이름 변경은 성공한다. 저장 시 유일성 위반도 같은 오류로 바꾼다. 같은 이름의 두 Tag를 하나로 만들려면 병합(TG-06)을 쓴다.
4. **저장과 응답.** 실제로 바뀐 경우에만 버전과 `updatedAt`을 올리고, 조회 때 관찰한 버전을 낙관적 동시성 원본 값으로 저장한다. 이름과 색상이 그대로인 요청은 저장하지 않고 현재 ETag와 함께 200을 반환한다. `TagUpdated` 이벤트는 Outbox를 구현한 뒤 같은 트랜잭션에 기록한다.
5. **연결.** 연결은 Tag 내부 ID를 참조하므로 이름·색상을 바꿔도 연결은 그대로다. 다음 조회부터 모든 파일에 새 이름과 색상이 보인다. 자동 태그는 키로 Tag를 찾으므로 이름을 바꾼 Tag에도 같은 그룹의 파일이 계속 붙는다(기본값 12). 연결된 파일의 버전은 바뀌지 않는다.

### 삭제 (TG-05)

1. **처리 순서.** 트랜잭션에서 Space 상태를 재확인하고, Tag를 행 잠금(`FOR NO KEY UPDATE`)과 함께 읽는다. 없거나 `DELETED`이면 404(기본값 3), 버전이 `If-Match`와 다르면 412다.
2. **삭제.** `Tag.Delete`로 `DELETED`와 삭제 시각을 기록하고 버전을 올린다. 자동 태그 키는 지우지 않는다. 같은 트랜잭션에서 그 Tag의 삭제되지 않은 연결을 모두 제거한다. Tag 상태 변경과 연결 제거는 함께 커밋되거나 함께 취소된다.
3. **일괄 제거.** 한 Tag가 많은 파일에 붙어 있을 수 있으므로, 연결을 도메인 객체로 하나씩 읽지 않고 저장소가 Tag 내부 ID 기준의 집합 갱신으로 `deleted_at`을 기록한다. 영향받은 파일의 버전은 올리지 않는다. 그래서 삭제 전에 받은 파일 ETag로 TG-07이나 이름 변경을 보내도 412가 되지 않는다. 삭제된 Tag는 다시 붙일 수 없으므로(404), 삭제 전 화면을 기준으로 한 교체가 제거된 연결을 되살리지 않는다.
4. **응답.** 204다. 삭제 후 같은 이름으로 새 Tag를 만들 수 있지만 PublicId가 다른 별개의 Tag이며, 이전 연결은 돌아오지 않는다. 같은 삭제를 반복하면 404다(기본값 3). 자동 태그 키가 있는 Tag를 지우면 키가 삭제된 Tag에 남으므로, 같은 그룹의 파일이 올라와도 Tag를 다시 만들거나 붙이지 않는다. 삭제가 그 그룹의 자동 태그를 끄는 방법이다(기본값 12). `TagDeleted` 이벤트는 Outbox를 구현한 뒤 같은 트랜잭션에 기록한다.

### 병합 (TG-06)

동의어나 중복으로 생긴 Tag를 하나로 합친다. 원본 Tag의 연결을 대상 Tag로 옮기고 원본은 삭제한다. 경로와 요청 형태는 기본값 9를 따른다.

```json
{
  "sourceTagPublicIds": [
    "01977b65-f870-7402-b95f-06df49fe6002"
  ]
}
```

1. **본문.** `sourceTagPublicIds`는 필수 배열이며 1~20개다. 누락·`null`·빈 배열, 잘못된 PublicId, 중복, 대상 Tag 포함, 20개 초과는 400이다. 대상 Tag의 `If-Match`가 없으면 428이다(기본값 9).
2. **처리 순서.** Space 상태 재확인 → 대상과 원본 Tag를 내부 ID 순서로 행 잠금(`FOR NO KEY UPDATE`)과 함께 읽기 → 대상 확인(404) → 대상 `If-Match` 대조(412) → 원본 확인(404) → 연결 이동 → 원본 삭제 → 저장 순서로 처리한다. 대상이나 원본 중 하나라도 없거나, 다른 Space 소속이거나, `DELETED`이면 404다(기본값 3).
3. **연결 이동.** 원본 Tag의 삭제되지 않은 연결 중 같은 파일에 대상 Tag 연결이 없는 것은 대상 Tag로 옮기며, 처음 붙인 사람과 시각은 그대로 둔다. 같은 파일에 이미 대상 연결이 있으면 원본 연결은 제거한다. TG-05처럼 저장소가 Tag 내부 ID 기준의 집합 갱신으로 처리하며, 옮긴 연결은 행을 그대로 두고 `tag_id`만 바꾼다([Tag Repository 기본값 3](../repositories/tag-repositories.md#저장소-기본값)). 파일당 태그 수는 늘지 않으므로 20개 상한(기본값 5)을 넘지 않는다.
4. **원본 삭제.** 원본 Tag는 `Tag.MergeInto`로 `DELETED`와 삭제 시각을 기록하고 이름을 놓는다. 대상 Tag의 이름·색상·버전은 바뀌지 않는다. 원본에 자동 태그 키가 있고 대상에 키가 없으면 `MergeInto`가 키를 대상으로 옮기므로, 이후 그 그룹의 파일에는 대상 Tag가 붙는다(기본값 12). 키는 Space 안에서 유일하므로 저장할 때 원본의 키를 먼저 비우고 대상에 붙인다. 대상에 이미 키가 있으면 원본의 키는 삭제된 원본에 남아, TG-05처럼 그 그룹의 자동 태그가 꺼진다. 원본은 잠근 순서(내부 ID 순서)로 병합하므로 키가 있는 원본이 여럿이면 첫 원본의 키만 옮겨진다.
5. **파일 버전.** 연결이 옮겨지거나 제거된 파일의 버전은 올리지 않는다. 원본 Tag는 다시 붙일 수 없으므로(404), TG-05와 같이 이전 ETag로 보낸 교체가 병합 결과를 되돌리지 않는다.
6. **응답.** 200과 대상 Tag를 반환하며, 대상 버전이 그대로이므로 ETag도 그대로다. 같은 병합을 반복하면 원본이 이미 `DELETED`라 404다. `TagsMerged` 이벤트는 Outbox를 구현한 뒤 같은 트랜잭션에 기록한다.

## 파일 태그

### 파일 태그 전체 교체 (TG-07)

`PUT F/tags`는 본문의 `tagPublicIds`로 파일의 태그 집합 전체를 바꾼다. 자동 태그도 같은 태그이므로 함께 바뀌며, 빈 배열은 모든 태그를 제거한다. [API 설계](../../.llm/api/trash-tags.md#5-file-tag-교체)

```json
{
  "tagPublicIds": [
    "01977b65-b844-7916-867d-828701d16001"
  ]
}
```

1. **입력.** `tagPublicIds`는 필수 배열이다. 누락·`null`, 잘못된 PublicId, 중복, 20개 초과는 400이다(기본값 5). 자동 태그로 21개가 된 파일도 요청은 20개까지이므로, 고치려면 하나 이상 빼야 한다. `If-Match`에는 파일 ETag를 보낸다(기본값 1). FL-01·FL-02 응답이나 직전 TG-07 응답의 ETag이며, 없으면 428이다.
2. **잠금과 범위.** 트랜잭션 첫 단계에서 Mount 행을 공유 잠금(`FOR SHARE`)으로 잠그고 Mount와 Space가 `ACTIVE`인지 다시 확인한다. 보관 상태이면 409 `MOUNT_ARCHIVED`·`SPACE_ARCHIVED`다. 파일 이름 변경(FL-02)과 같은 단계이므로 `ContentUseCaseSupport.ConfirmActiveScopeAsync`를 재사용한다. 이 잠금으로 Mount 보관, 그리고 배타 잠금을 쓰는 폴더 이동·휴지통 요청과 직렬화된다.
3. **처리 순서.** 파일 조회(404) → 파일 버전과 `If-Match` 대조(412) → 파일과 조상의 `ACTIVE` 확인(409 `FILE_INVALID_STATUS`, 기본값 6) → 요청한 Tag 확인(404) → 변경 여부 판단 → 도메인 행위 → 저장 순서로 처리한다. 대상 파일 쪽 확인은 FL-02와 같은 순서다.
   - 파일은 경로의 Mount 안에서 찾는다. 다른 Mount·Space의 파일, 파일 자리의 폴더 PublicId, `PURGING`·`PURGED` 파일은 404다.
   - 요청한 Tag는 같은 Space의 `ACTIVE` Tag를 내부 ID 순서로 공유 잠금(`FOR SHARE`)을 걸어 읽는다. 하나라도 없거나, 다른 Space 소속이거나, `DELETED`이면 404다. MB-03의 Role 확인과 같은 방식이다.
   - 악성 탐지 여부와 대응 단계는 교체를 막지 않는다(FL-02와 같다, 기본값 6).
4. **변경 판단.** 삭제되지 않은 연결의 Tag 집합과 요청 집합을 비교한다. 순서만 다른 같은 집합이면 저장하지 않고 현재 파일 ETag와 함께 200을 반환한다. 유지하는 연결은 다시 만들지 않으므로 처음 붙인 사람(자동으로 붙였으면 없음)과 시각이 남는다.
5. **도메인 행위와 저장.** 집합이 바뀌면 `File.MarkTagsChanged`로 파일 버전과 `updatedAt`을 한 번 올린다. 새 Tag는 `FileTag.Attach`에 파일, Tag, 요청자 사용자 ID, `IClock.UtcNow`를 넘겨 추가하고, 빠진 Tag의 연결은 `FileTag.Remove`로 제거한다. 파일 변경은 조회 때 관찰한 버전을 낙관적 동시성 원본 값으로 등록해 연결 변경과 함께 저장한다. 저장 시 버전 충돌이나 연결 유일성 위반은 동시 변경으로 보고 412로 바꾼다. `FileTagsChanged` 이벤트는 Outbox를 구현한 뒤 같은 트랜잭션에 기록한다.
6. **응답.** `filePublicId`와 `tags`를 반환한다. `tags`는 같은 트랜잭션에서 `IFileAnnotationReader`로 읽은 연결에 FL-01과 같은 표시 규칙(`ProjectTags`)을 적용한 결과이며, 항목은 `tagPublicId`, `name`, `color`다. `ETag`는 올라간 파일 버전이므로, 클라이언트는 이 값으로 다음 교체나 이름 변경(FL-02)을 이어서 보낼 수 있다.
7. **ETag 경합.** 이름 변경(FL-02), 검사 판정(FL-04), 자동 태그 적용(TG-08)도 파일 버전을 올린다. 그래서 업로드 직후나 다른 사용자가 파일을 바꾼 뒤, 또는 자동 태그가 붙은 뒤에 이전 ETag로 교체하면 412가 될 수 있다. 이때 클라이언트는 FL-01로 ETag와 현재 태그를 다시 받는다. Tag 변경·삭제·병합은 파일 버전을 올리지 않으므로 이 경합에 들어가지 않는다.

### 자동 태그 적용 (TG-08)

METADATA 분석이 [Magika](https://github.com/google/magika)로 판별한 파일 유형 그룹을 태그로 붙이는 Worker 유즈케이스 안의 단계다. 분석 완료, 파일의 최신 METADATA 결과 갱신, 필요한 Tag 생성, 연결 추가, Outbox 기록은 한 트랜잭션이다. 사용자 API는 없다. [FileAnalysis 도메인](../../.llm/domains/file-analysis.md)

1. **판별.** 업로드 뒤 METADATA 분석 Worker가 Magika를 기본 예측 모드(high-confidence)로 실행하고, 결과에 파일 유형 그룹(`group`)을 담는다(기본값 11). Magika는 파일 앞뒤 약 2KB만 읽으며, 확신이 낮으면 `txt`·`unknown` 같은 일반 유형을 돌려준다.
2. **반영 조건.** 그 METADATA 분석이 파일의 최신 METADATA 결과(`files.latest_metadata_analysis_id`)가 될 때만 붙이므로, 늦게 끝난 이전 실행은 태그를 바꾸지 않는다(기본값 7). 또 파일에 반영된 METADATA 결과가 없던 경우, 즉 첫 결과에서만 붙이고 이후 재분석은 태그를 바꾸지 않는다(기본값 8).
3. **대상 상태.** 사용자 쓰기가 아니므로 Space·Mount가 보관 상태여도, 파일이 휴지통에 있어도 붙인다. 그래서 복원한 파일에도 자동 태그가 남는다. 파일이 `PURGING`·`PURGED`이거나 없으면, 또는 Space가 `DELETING`·`DELETED`이면 태그를 붙이지 않고 분석만 끝낸다(기본값 7).
4. **태그 단위.** 그룹 하나를 태그 하나로 붙인다. 그룹이 `inode`(빈 파일·디렉터리 등)나 `unknown`이면 붙이지 않는다. 세부 유형(`label`)은 태그로 쓰지 않는다(기본값 10).
5. **Tag 찾기와 생성.** Tag는 자동 태그 키 `magika:{그룹}`으로 찾는다(기본값 12).
   - 그 키를 가진 Tag를 상태와 관계없이 공유 잠금(`FOR SHARE`)으로 읽는다. `ACTIVE`이면 그 Tag를 붙이고, `DELETED`이면 사용자가 그 그룹을 끈 것이므로 붙이지 않는다.
   - 키를 가진 Tag가 없으면 비교 이름이 그룹 값과 같은 `ACTIVE` Tag를 행 잠금(`FOR NO KEY UPDATE`)으로 읽는다. 그 Tag에 키가 없으면 `Tag.AssignAutoTagKey`로 키를 붙여 쓴다. 다른 그룹의 키가 있으면 키를 붙일 수도, 같은 이름으로 새로 만들 수도 없으므로 붙이지 않는다.
   - 둘 다 없으면 `Tag.CreateForAutoTag`로 시스템 Tag를 만든다(기본값 2). 생성자가 없고, 이름은 그룹 값 그대로이며, 색상은 그룹마다 정한 고정값이다(기본값 13).
   - 키 붙이기와 시스템 생성은 사용자 요청이 아니므로 `TAGS_MANAGE`와 멱등 키를 쓰지 않는다. 시스템 생성은 사용자 생성과 같은 `TagCreated` 이벤트를 남기고, 키 붙이기는 Tag 버전을 올리지 않는다. 만든 Tag와 키를 붙인 Tag는 일반 Tag라 TG-04~07로 바꾸거나 지울 수 있다.
6. **추가.** 파일에 그 Tag의 연결이 없을 때만 `FileTag.Attach`에 파일, Tag, 생성자 없음, `IClock.UtcNow`를 넘겨 붙인다. 이미 붙은 연결은 그대로 두고 어떤 연결도 지우지 않는다. 파일당 상한은 보지 않으므로, 사용자가 20개를 붙인 파일은 21개가 된다(기본값 5).
7. **파일 버전.** 붙였으면 `File.MarkTagsChanged`로 파일 버전과 `updatedAt`을 올리고, 관찰한 파일 버전을 원본 값으로 저장한다. TG-07이 태그 집합 전체를 교체하기 때문이다. 버전을 올리지 않으면 자동 태그가 붙기 전에 받은 ETag로 보낸 교체가 412 없이 통과해, 사용자가 본 적 없는 자동 태그를 지운다. 버전이 충돌하면 분석 반영 전체를 롤백한 뒤 같은 판별 결과로 반영 트랜잭션만 다시 시도하고, 그래도 충돌하면 Worker가 같은 job을 다시 처리한다(FL-04와 같은 방식, [FileAnalysis 기본값 14](file-analysis-use-cases.md#분석-기본값)). 시스템 Tag 생성이나 연결 추가가 동시 처리와 겹쳐 유일성 위반으로 실패할 때도 같은 방식으로 반영만 다시 시도한다([동시성](#동시성)).
8. **멱등.** 같은 분석의 적용은 멱등하다. 재전달된 job은 분석이 이미 완료된 것을 확인하고 아무것도 바꾸지 않는다.
9. **잠금과 이벤트.** 트리 구조가 바뀌지 않으므로 Mount 잠금은 쓰지 않는다. 같은 파일의 분석 완료끼리는 최신 METADATA 결과를 갱신하는 FileAnalysis 흐름이 직렬화한다. 태그를 붙였으면 사용자 교체와 같은 `FileTagsChanged` 이벤트를 Outbox에 기록한다.

## 동시성

- **Tag 삭제·병합과 연결 추가.** TG-05·TG-06은 관련 Tag 행을 잠근 뒤 연결을 제거하거나 옮기고, TG-07·TG-08은 붙일 Tag를 `ACTIVE` 조건과 공유 잠금으로 읽는다. 연결 추가가 먼저 잠그면 삭제·병합은 그 커밋을 기다렸다가 새 연결까지 처리한다. 삭제·병합이 먼저 잠그면 연결 추가는 그 커밋을 기다린 뒤 `DELETED`를 보고 404(TG-07)나 제외(TG-08)로 끝난다. 그래서 `DELETED` Tag에 삭제되지 않은 연결이 남지 않는다. 외래 키 확인이 거는 `FOR KEY SHARE`는 Tag 상태를 보지 않으므로 이 경합을 막지 못한다.
- **잠금 순서.** 여러 Tag 행을 잠그는 TG-06·07·08은 모두 내부 ID 순서로 잠근다. 그래서 같은 Tag들을 다루는 병합·교체·자동 적용끼리 교착되지 않으며, 늦게 잠근 쪽은 먼저 커밋된 결과를 보고 끝난다.
- **자동 Tag 생성.** 같은 Space에서 같은 그룹의 파일 여럿을 동시에 처리하면 Tag 생성이 겹친다. 자동 태그 키 유일성과 활성 이름 유일성이 하나만 통과시키고, 나머지 트랜잭션은 저장이 `TAG_NAME_CONFLICT`나 `TAG_AUTO_TAG_KEY_CONFLICT`로 실패하므로 반영을 롤백한 뒤 같은 판별 결과로 반영만 다시 시도해 만들어진 Tag에 연결한다(FileAnalysis 기본값 14). 사용자가 같은 이름의 Tag를 먼저 만들었으면 재시도에서 그 Tag에 키를 붙인다. 같은 Tag에 키를 붙이는 적용끼리는 행 잠금으로 직렬화되며, 늦은 쪽은 이미 붙은 키를 보고 그 Tag를 쓴다.
- **자동 태그 키와 Tag 변경.** 키는 Tag 버전에 들어가지 않으므로 낙관적 동시성으로 지킬 수 없다. 그래서 Tag 행을 바꾸는 TG-04·05·06과 TG-08의 키 붙이기는 모두 Tag 행을 `FOR NO KEY UPDATE`로 잠그고 읽는다. 이름 변경이 키 붙이기나 병합의 키 이동과 겹쳐도 늦은 쪽이 최신 행을 읽으므로, 키가 이전 값으로 덮어써지지 않는다.
- **같은 파일의 동시 변경.** TG-07은 파일 버전으로 낙관적 동시성을 확인한다. 같은 파일에서 파일 버전을 올리는 쓰기가 겹치면 먼저 커밋한 쪽만 반영된다. 이런 쓰기에는 TG-07, TG-08, 이름 변경(FL-02), 검사 판정(FL-04), 휴지통 요청의 `BeginTrash`가 있다. 늦은 TG-07은 412이고, 늦은 TG-08은 롤백 뒤 반영만 다시 시도한다(기본값 1). TG-08의 연결 추가가 파일 버전보다 먼저 `file_tags` 유일성에 걸려 `FILE_TAG_CONFLICT`로 실패해도 같으며, 재시도는 이미 붙은 연결을 보고 건너뛴다.
- **이름 경합.** 같은 이름의 동시 생성·변경은 활성 이름 부분 유일 인덱스가 하나만 통과시키고, 나머지 사용자 요청은 409 `TAG_NAME_CONFLICT`다.
- **Mount 잠금.** TG-07의 Mount 공유 잠금은 같은 Mount의 파일 이름 변경과는 함께 들어가고, 폴더 이동·휴지통 요청의 배타 잠금과는 직렬화된다. 그래서 휴지통 처리가 시작된 조상 아래의 파일에는 교체가 커밋되지 않는다.

## 오류 계약

| 상황 | API 결과 |
|---|---|
| 잘못된 UUID·필드, 이름·색상 규칙 위반, 빈 PATCH, `null` 필드, 허용하지 않는 `sort`·`direction` 값, 범위 밖 `limit`, `tagPublicIds` 누락·중복·개수 초과, 병합 원본 목록의 누락·중복·대상 포함·개수 위반, 잘못된 `If-Match` 형식 | 400 `REQUEST_VALIDATION_FAILED`(이름은 `name`/`TAG_NAME_INVALID`, 색상은 `color`/`TAG_INVALID_COLOR`) |
| 위조됐거나 조회 조건과 맞지 않는 cursor | 400 `CURSOR_INVALID` |
| Session 인증 실패 | 401 공통 인증 오류 |
| Space·Tag·Mount·파일 미존재, 다른 Space의 Tag·파일, `DELETED` Tag(기본값 3), `SPACE_VIEW`·`TAGS_MANAGE`·`MOUNT_VIEW`·`FILES_READ` 부족, `DELETING`·`DELETED` Space, `PURGING`·`PURGED` 파일 | 404 `RESOURCE_NOT_FOUND` |
| 같은 Space에 비교 이름이 같은 `ACTIVE` Tag가 있음 | 409 `TAG_NAME_CONFLICT` |
| TG-07의 대상 파일이나 그 조상이 `ACTIVE`가 아님(기본값 6) | 409 `FILE_INVALID_STATUS` |
| 보관된 Space·Mount에 쓰기 | 409 `SPACE_ARCHIVED`·`MOUNT_ARCHIVED` |
| 멱등 키를 다른 입력에 재사용했거나 동일 요청이 처리 중 | 409 `IDEMPOTENCY_KEY_REUSED`·`IDEMPOTENCY_REQUEST_IN_PROGRESS` |
| Tag·파일 ETag 불일치, 저장 시 버전 충돌, TG-07에서 같은 연결의 동시 추가 | 412 `PRECONDITION_FAILED` |
| TG-04·05·06·07의 `If-Match` 누락 | 428 `PRECONDITION_REQUIRED` |
| PostgreSQL 가용성 장애 | 503 `DEPENDENCY_UNAVAILABLE` |

Space 필터는 Space 접근 자격, Space 상태, 요구 권한 순서로 확인한다. 그래서 `TAGS_MANAGE`가 없는 사용자도 보관된 Space에 쓰기를 요청하면 409를 받는다. Mount 경로의 확인 순서는 [Folder 오류 계약](folder-use-cases.md#오류-계약)과 같고, Space 권한 `TAGS_MANAGE`는 Mount 요구 권한 다음에 확인한다. 도메인 불변 조건 위반(`CONTENT_INVALID_STATE`, 경합으로 생긴 `TAG_INVALID_STATUS`)은 409 `REQUEST_CONFLICT`로 바꾼다. TG-08은 HTTP 응답이 없으며 실패를 Worker 재시도로 처리한다.

## 다른 유즈케이스와의 경계

- **표시·검색.** FL-01과 목록·검색 항목의 `tags`, 검색의 `tagPublicId` 조건은 File·Content 유즈케이스가 맡는다. `IFileAnnotationReader`와 검색 저장소가 `tags`·`file_tags`를 읽어 채우며, 삭제되지 않은 연결 중 `ACTIVE` Tag에 연결된 것만 쓴다. 사용자가 붙인 태그와 자동 태그를 구분하지 않는다. Tag 유즈케이스의 변경은 다음 조회부터 보인다.
- **File.** TG-07·TG-08은 파일 버전과 `updatedAt`을 올리므로 FL-01의 ETag, 상세·목록의 `updatedAt`, `UPDATED_AT` 정렬에 반영된다. 파일의 다른 변경과 같은 버전을 두고 경합한다. [File 상세의 ETag](file-use-cases.md#조회)
- **FileAnalysis.** TG-08은 METADATA 결과를 반영하는 FileAnalysis Worker 유즈케이스(FA-02)가 호출한다. Magika 연동과 METADATA 결과 schema는 [FileAnalysis 유즈케이스](file-analysis-use-cases.md#metadata)에서 정했다. Worker 이미지에 버전을 고정한 공식 CLI로 판별하고, 결과로 `mimeType`을 고치지 않으며, Magika 모델이 바뀌어도 기존 파일을 다시 판별하지 않는다. 악성 탐지 파일에도 판별과 자동 태그를 적용한다. 유형 태그는 형식만 드러내기 때문이다(FileAnalysis 기본값 5~8). LLM 기반 AI 요약(`AI_METADATA`)은 v1에서 뺐으므로 태그와 관련된 다른 분석은 없다.
- **휴지통.** 휴지통에 들어간 파일의 연결은 그대로 둔다. 목록·검색에는 파일 자체가 나오지 않고, `TRASHED` 파일의 FL-01 상세에는 태그가 그대로 보이며, 복원하면 태그도 함께 돌아온다. TG-07은 휴지통의 파일을 바꾸지 않는다(기본값 6). 영구 삭제된 파일의 연결은 메타데이터를 정리할 때 파일 행보다 먼저 hard delete한다. [콘텐츠 테이블의 삭제 순서](../../.llm/database/content.md#관계-생성삭제-순서)
- **Space 삭제.** Space 정리 흐름이 소속 콘텐츠와 함께 `file_tags`와 `tags`를 지운 뒤 Mount와 Space를 지운다. `DELETING`·`DELETED` Space에서는 Tag API가 404이므로 Tag 유즈케이스가 따로 처리하지 않는다.
- **Mount.** Mount 보관은 그 Mount에 있는 파일의 TG-07만 막는다. 태그 정의는 Space가 `ACTIVE`이면 계속 관리할 수 있으며, Mount 권한 덮어쓰기는 태그 정의의 조회·관리에 영향을 주지 않는다.
- **멤버십.** 멤버를 제거해도 그 사람이 만든 Tag와 붙인 연결은 남는다. 생성자는 응답에 나오지 않는다.

## Core 구현 계약

| 유즈케이스 | 입력 | 결과 |
|---|---|---|
| `ListTagsUseCase` (TG-01) | `ListTagsQuery(Space, Cursor, Limit, Sort, Descending)` | `TagPageDto(Items, NextCursor)` |
| `GetTagUseCase` (TG-02) | `GetTagQuery(Space, TagPublicId)` | `TagResultDto(Tag, Version)` |
| `CreateTagUseCase` (TG-03) | `CreateTagCommand(Space, Name, Color)` | `TagResultDto` |
| `UpdateTagUseCase` (TG-04) | `UpdateTagCommand(Space, TagPublicId, ExpectedVersion, Name?, Color?)` | `TagResultDto` |
| `DeleteTagUseCase` (TG-05) | `DeleteTagCommand(Space, TagPublicId, ExpectedVersion)` | 삭제 결과(API는 본문 없는 204) |
| `MergeTagsUseCase` (TG-06) | `MergeTagsCommand(Space, TargetTagPublicId, ExpectedVersion, SourceTagPublicIds)` | `TagResultDto` |
| `ReplaceFileTagsUseCase` (TG-07) | `ReplaceFileTagsCommand(Mount, FilePublicId, ExpectedVersion, TagPublicIds)` | `FileTagSetResultDto(FilePublicId, Tags, Version)` |

- `Space`는 `AuthorizedSpaceContext`, `Mount`는 `AuthorizedMountContext`다. `TagDto`는 TG-01·02의 항목 필드를 담는다. `Sort`는 `TagListSort`(`Name`·`CreatedAt`)이고, 생략한 정렬과 방향은 API가 기본값(`CreatedAt`, 내림차순)으로 채워 넘긴다.
- TG-04의 생략한 값은 null로 받아 유지한다. API가 명시적 null을 먼저 400으로 거부하므로 Core에서 null은 생략만 뜻한다.
- TG-06의 `ExpectedVersion`은 대상 Tag 버전이다. TG-07의 `ExpectedVersion`과 결과의 `Version`은 파일 버전이고, `Tags`는 `FileTagDto(TagPublicId, Name, Color)` 목록이다.
- TG-08은 독립 유즈케이스로 등록하지 않고, FL-04처럼 FileAnalysis 완료 유즈케이스 안의 단계로 구현한다. 입력은 파일 내부 ID와 METADATA 결과의 Magika 그룹이다. 포트는 FA-02(`ExecuteFileAnalysisUseCase`)가 생성자로 받고, 동작은 FA-02 테스트 명세로 검증한다.
- TG-01~07은 `UseCases/Tags` 아래에 두고 `AddTagServices`에서 `AddLoggedUseCase`로 등록한다. `.llm`의 `ITagUseCases` 묶음 인터페이스 대신 이 저장소의 유즈케이스별 `IUseCase<TInput, TOutput>` 계약을 따른다.

포트 이름은 구현할 때 조정할 수 있지만 책임은 다음과 같이 나눈다. 잠금과 쓰기 포트를 트랜잭션 밖에서 호출하면 programmer error로 처리한다.

| 포트 | 책임 |
|---|---|
| `ITagReader` | Space 내부 ID와 Tag PublicId로 `Tag` 독립 snapshot을 반환하며, 범위 밖이면 null이다. TG-04·05는 행 잠금과 함께, TG-06은 대상·원본을 내부 ID 순서의 행 잠금과 함께 읽는다. TG-07은 PublicId 집합으로 같은 Space의 `ACTIVE` Tag를 내부 ID 순서의 공유 잠금과 함께 읽는다. |
| `ITagListReader` | Space의 `ACTIVE` Tag를 정렬(`NAME`·`CREATED_AT`)·방향·cursor로 한 페이지 읽는다. 정렬 값이 같으면 PublicId 순서를 쓴다. |
| `ITagNameConflictReader` | 같은 Space의 `ACTIVE` Tag 중 비교 이름이 같은 Tag가 있는지 반환한다. 제외할 Tag를 받는다. |
| `ITagWriter` | 새 Tag를 등록하거나(TG-08의 시스템 생성 포함), 관찰한 버전을 원본 값으로 변경을 등록한다. 키만 바뀐 Tag(TG-08의 키 붙이기, TG-06의 대상)는 버전이 그대로이므로 읽은 버전을 그대로 원본 값으로 쓴다. |
| `IFileTagReader` | 파일 내부 ID로 삭제되지 않은 연결을 읽는다. TG-08은 이미 붙은 연결을 이것으로 확인한다. |
| `IFileTagWriter` | 연결의 추가·제거를 등록한다. Tag 하나의 삭제되지 않은 연결을 집합 갱신으로 제거하거나(TG-05), 대상 Tag로 옮기고 겹치는 연결을 제거한다(TG-06). |
| `IFileAnalysisAutoTagReader` | TG-08 전용 조회로 FA-02가 받는다. 자동 태그 키로 Tag를 상태와 관계없이 공유 잠금과 함께 읽고, 없으면 비교 이름이 같은 `ACTIVE` Tag를 행 잠금(`FOR NO KEY UPDATE`)과 함께 읽는다. 둘 다 독립 snapshot이며 없으면 null이다. |
| `ITagCreatedEventWriter` | 새 Tag의 `TagCreated`를 현재 트랜잭션의 Outbox에 등록한다. TG-08의 시스템 생성이 쓰고, TG-01도 Outbox를 구현할 때 같은 포트를 쓴다. |
| `IFileAnalysisAutoTagColorSelector` | TG-08이 만드는 시스템 Tag의 색상을 Magika 그룹으로 정한다(기본값 13). FA-02의 미리보기 종류 선택처럼 Core 정책이다. |

`ContentUseCaseSupport.ConfirmActiveScopeAsync`(`IContentTreeLock`·`ISpaceAuthorizationReader`), `IFileReader`, `IFolderAncestryReader`, `IFileAnnotationReader`와 `FileUseCaseSupport.ProjectTags`를 재사용한다. TG-07·TG-08의 파일 버전 변경은 FL-02와 같은 `IFileWriter`로 등록한다. TG-03~06의 Space 상태 재확인은 초대 폐기처럼 기존 Space 조회 포트를 쓰고, 공통 `IUnitOfWork`, `ITransactionExecutor`, `IClock`을 쓴다. TG-08의 파일은 FA-02가 `IFileAccessReader`의 내부 ID 조회(RP-39)로 읽어 넘긴다. 각 포트의 PostgreSQL 저장소 계약은 [Tag Repository](../repositories/tag-repositories.md)에 있다. [Repository 공통 계약](../repositories/persistence-repositories.md)

## 선행 변경

- **인가.** `MountAuthorizationFilter`와 `MountAuthorizationQuery`는 Mount 범위 권한만 요구 권한으로 받고, 그 밖의 권한을 넘기면 예외를 던진다. TG-07이 Space 권한 `TAGS_MANAGE`를 함께 요구하도록 필터가 Space 범위 요구 권한을 따로 받게 한다. 이 권한은 Mount 요구 권한 다음에 `AuthorizedMountContext.Space`의 유효 권한으로 확인하며, 부족하면 같은 마스킹(404)을 쓴다. Space 권한은 Mount 덮어쓰기의 영향을 받지 않는다. [Mount 인가 정책](../../src/CloudSharp.Core/Policies/Authorization/MountAuthorizationPolicy.cs)
- **오류 코드.** `TAG_NAME_CONFLICT`를 추가하고 HTTP 카탈로그에 409로 등록한다. 입력 검증용 코드(`TAG_CHANGES_REQUIRED`, `TAG_EXPECTED_VERSION_INVALID`, `TAG_PUBLIC_ID_INVALID`, 목록의 `TAG_LIST_LIMIT_INVALID`·`TAG_LIST_SORT_INVALID`, 병합 원본 목록 오류, `tagPublicIds` 목록 오류)는 400 필드 오류로 나가므로 카탈로그에 등록하지 않는다. TG-07의 버전 형식 오류는 기존 `FILE_EXPECTED_VERSION_INVALID`를 쓴다. UnitOfWork는 Tag 활성 이름 유일성 위반을 `TAG_NAME_CONFLICT`로, 자동 태그 키 유일성 위반을 내부 코드 `TAG_AUTO_TAG_KEY_CONFLICT`로, `file_tags` 유일성 위반을 내부 코드 `FILE_TAG_CONFLICT`로 바꾼다. 출처가 없어졌으므로 `AUTO_TAG_ANALYSIS_REQUIRED`(`ErrorCodes.Tag.AutoAnalysisRequired`)는 지웠다. Folder·File 유즈케이스에서 정한 `FILE_INVALID_STATUS`·`MOUNT_ARCHIVED`의 카탈로그 등록도 TG-07에 필요하다. [오류 카탈로그](../../src/CloudSharp.Api/Contracts/Mapping/ErrorHttpStatusCodeCatalog.cs)
- **Tag 도메인(반영함).** `Tag.Rename`과 `ChangeColor`를 차례로 부르면 버전이 2 오르고, 두 번째 행위가 실패하면 첫 변경이 객체에 남는다. 그래서 Folder·File의 이름·위치 동시 변경처럼 `UpdateNameAndColor(name, color, now)`를 추가했다. 이름과 색상을 함께 검증하고 버전을 한 번만 올리며, null로 넘긴 값은 유지한다. 병합 원본을 `DELETED`로 바꾸는 `MergeInto(target, now)`도 추가했다. 대상이 같은 Space의 다른 `ACTIVE` Tag인지 확인하고, 삭제처럼 삭제 시각을 기록하고 버전을 올린다. 자동 태그 키 `AutoTagKey`를 더했다(기본값 12). 시스템 Tag는 생성자 없이 키·이름·색상을 받는 `CreateForAutoTag`로 만들고, 사용자 Tag의 `Create`는 생성자를 반드시 받는다. 같은 이름의 기존 Tag에는 `AssignAutoTagKey`로 키를 붙인다. 키를 붙이거나 옮겨도 버전과 `UpdatedAt`은 그대로다. `MergeInto`는 대상에 키가 없으면 원본의 키를 대상으로 옮기고, `Delete`는 키를 남긴다. `Reconstitute`는 생성자 없음과 키를 받는다. [Tag 코드](../../src/CloudSharp.Core/Domain/Tags/Tag.cs)
- **FileTag 도메인(반영함).** `FileTag`에서 `Source`·`AnalysisId`·`Confidence`·`Provider`, `AttachAuto`, `FileTagSource`를 지웠다. `AttachManual`은 생성자를 선택값으로 받는 `Attach(file, tag, createdByUserId?, now)`로 바꿨고, 자동으로 붙인 연결은 생성자가 null이다. `Reconstitute`와 도메인 테스트도 함께 고쳤다. [FileTag 코드](../../src/CloudSharp.Core/Domain/Tags/FileTag.cs)
- **File 도메인(반영함).** `File`에 태그 집합 변경을 기록하는 `MarkTagsChanged(now)`를 추가했다. `PURGING`·`PURGED` 파일에는 허용하지 않으며, 검사 판정 같은 다른 행위처럼 버전과 `updatedAt`을 한 번 올린다. TG-08은 휴지통 파일에도 태그를 붙이므로 도메인 규칙은 TG-07보다 넓게 두고, TG-07의 `ACTIVE`·조상 확인(기본값 6)은 유즈케이스가 맡는다.
- **표시(반영함).** `FileTagDto`와 `FileTagReadSnapshot`에서 `Source`·`Confidence`를 지웠다. `ProjectTags`는 같은 Tag를 한 번만 담고, 출처 그룹 없이 비교 이름·PublicId 순서로 정렬한다. 이를 기대하던 File·Content 유즈케이스 테스트도 고쳤다. [태그 표시 코드](../../src/CloudSharp.Core/UseCases/Files/FileUseCaseSupport.cs)
- **스키마.** [테이블 설계](../../.llm/database/content.md#tags)에 따라 `tags`·`file_tags`의 EF 엔티티와 `tag_status_t`를 등록했다. 기존 DB용 migration은 남아 있다. `tags.created_by_user_id`는 시스템이 만든 Tag에서 null이다. `file_tags`에는 출처·분석·신뢰도·provider 열이 없고, `created_by_user_id`는 자동으로 붙인 연결에서 null이다. 삭제되지 않은 연결은 `(file_id, tag_id)`가 유일하다. 출처 ENUM `file_tag_source_t`는 만들지 않으며, 아직 어떤 migration에도 없으므로 ENUM 값 삭제 금지 규칙에 걸리지 않는다. 두 테이블은 `directory_entries`·`files` 다음에 만든다. 목록의 `CREATED_AT` 정렬 인덱스 `(space_id, status, created_at, public_id)`는 [Tag Repository 기본값 2](../repositories/tag-repositories.md#저장소-기본값)에서 정해 `.llm/database/content.md`와 EF Configuration, [기존 테이블용 인덱스 SQL](../../ops/migrations/add_listing_indexes.sql)에 반영했다. 자동 태그 키를 위해 `tags.auto_tag_key`(null 허용)와, 삭제된 Tag까지 포함하는 `(space_id, auto_tag_key)` 부분 유일 인덱스를 더했다(기본값 12).
- **읽기 연결.** `IFileAnnotationReader`의 태그 조회와 검색 저장소의 `tagPublicId` 조건을 두 테이블로 구현한다. [Content 유즈케이스의 남은 작업](content-use-cases.md#선행-변경)
- **설계 문서.** 이 문서의 결정을 다음 문서에 반영했다.
  - `.llm` 도메인: [Tag 도메인](../../.llm/domains/tag.md)(출처 제거, 병합, 자동 태그와 시스템 Tag 생성, 자동 태그 키, 삭제 Tag, 파일 버전 규칙), [File 도메인](../../.llm/domains/file.md)(`MarkTagsChanged`와 버전 규칙), [FileAnalysis 도메인](../../.llm/domains/file-analysis.md)(`AI_METADATA` 삭제, METADATA의 Magika 판별과 자동 태그 조건).
  - `.llm` 테이블·API: [콘텐츠 테이블](../../.llm/database/content.md#file_tags)과 ENUM 목록(`file_tags` 열·제약 정리, `tags.created_by_user_id` null 허용, `tags.auto_tag_key`와 키 유일 인덱스, `latest_ai_analysis_id`·`file_tag_source_t`·`AI_METADATA` 삭제), [휴지통·태그 API](../../.llm/api/trash-tags.md)(목록 정렬, 삭제 Tag, 병합, 삭제·병합의 자동 태그 키, 교체의 `If-Match`·본문 제한·파일 상태, 오류 변환), 콘텐츠 API(`aiMetadata` 삭제), MCP scope, [공통 계약](../../.llm/api/common-contract.md#9-idempotency-key)의 `Idempotency-Key` 필수 목록(Tag 생성).
  - 기획서·계획 문서: PFR-018·P3-09·Worker 작업을 Magika 파일 유형 판별로 바꿨고, 프로젝트 개요·설계 목록·개발 체크리스트의 AI metadata 항목도 맞췄다.
  - 권한 문서: 권한 계약, `docs/security/permissions.md`, 기획서·인가·검증·MCP 문서의 "MANUAL tag 교체" 표현을 "File tag 교체"로 바꾸고 병합 endpoint를 더했다.
  - File·Content 유즈케이스: ETag·`updatedAt`·태그 표시 설명을 고치고 `aiMetadata`를 지웠다.

## 태그 기본값

`.llm` 설계와 기존 유즈케이스 문서가 정하지 않았던 태그 동작을 다음과 같이 정했다.

| # | 항목 | 결정 | 고르지 않은 대안 |
|---|---|---|---|
| 1 | TG-07의 `If-Match` 대상 | 파일 버전을 쓴다. 파일의 태그 집합이 실제로 바뀌면(TG-07 교체, TG-08 자동 적용) 파일 버전과 `updatedAt`이 오르고, TG-07 응답 ETag는 새 파일 버전이다. Tag 변경·삭제·병합은 파일 버전을 바꾸지 않는다. 새 endpoint·컬럼이 없고, MB-03·MT-08처럼 상위 리소스 버전으로 하위 집합을 지킨다. 대신 이름 변경·검사 판정·자동 적용과 412로 경합한다. | 파일마다 태그 집합 전용 버전을 두고 `GET F/tags`로 ETag를 받는다. 다른 파일 쓰기와 경합하지 않지만 컬럼과 endpoint가 늘어난다. 또는 `If-Match` 없이 마지막 요청이 이기게 한다. 공통 계약의 PUT 규칙에 예외가 필요하고, 동시 편집에서 한쪽 변경이 사라진다. |
| 2 | 자동 태그의 Tag | 그룹에 맞는 Tag가 Space에 없으면 시스템이 만든다. 만든 Tag는 생성자가 없고 이후에는 일반 Tag다. | 기존 Tag에만 연결한다(이전 결정). 사용자가 같은 이름의 Tag를 미리 만들어야 붙는다. 또는 Space를 만들 때 유형 Tag를 미리 만든다. 쓰지 않는 유형의 빈 Tag도 목록에 생긴다. |
| 3 | `DELETED` Tag의 노출 | 모든 사용자 경로에서 없는 Tag로 본다. 목록에서 빼고 상세·수정·삭제·병합·TG-07은 404다. 삭제를 반복해도 404다. 응답의 `status`는 늘 `ACTIVE`지만 API 설계의 필드이므로 남긴다. | 상세는 휴지통 파일처럼 `DELETED`와 함께 200을 반환하고, 수정·삭제는 409 `TAG_INVALID_STATUS`로 둔다. 삭제를 재시도하면 버전 차이로 412가 되어 클라이언트 처리가 복잡해진다. |
| 4 | TG-01 정렬 | `sort`(`NAME`·`CREATED_AT`, 기본 `CREATED_AT`)와 `direction`(기본 `DESC`)을 받는다. 정렬 값이 같으면 PublicId에 같은 방향을 적용한다. | 비교 이름 오름차순으로 고정하고 `sort`·`direction`을 받지 않는다. 태그 선택 화면에는 맞지만 최근 만든 Tag를 먼저 볼 수 없다. |
| 5 | 파일당 태그 수 | 사용자가 정하는 집합(TG-07 본문)은 20개까지다. TG-07 본문의 중복 PublicId는 400이다(MB-03의 Role 교체와 같다). 자동 적용(TG-08)은 상한을 보지 않는다. 첫 결과에서 그룹 하나만 붙으므로 파일당 최대 21개이고, 21개인 파일을 TG-07로 고치려면 하나 이상 빼야 한다. | 개수 제한 없이 요청 크기만 제한한다. 중복을 하나로 합친다(검색의 `tagPublicId`와 같다). 자동 적용도 상한 안에서만 붙인다. 상한에 이른 파일은 자동 태그를 영영 받지 못한다. |
| 6 | TG-07의 파일 상태 | FL-02처럼 파일과 조상이 모두 `ACTIVE`일 때만 허용하고, 아니면 409 `FILE_INVALID_STATUS`다. 악성 탐지와 대응 단계는 막지 않는다. | 휴지통의 파일(`TRASHING`·`TRASHED`)도 허용한다. 조상 확인이 필요 없지만 휴지통 화면에서 태그를 고치는 흐름이 생긴다. |
| 7 | TG-08의 반영 범위 | 그 METADATA 분석이 파일의 최신 METADATA 결과가 될 때만 태그를 붙인다. 파일이 `PURGING`·`PURGED`이거나 Space가 `DELETING`·`DELETED`이면 붙이지 않는다. 휴지통 파일과 보관된 Space·Mount에는 붙인다(FL-04와 같은 이유). | 완료된 분석마다 붙인다. 늦게 끝난 이전 실행의 결과가 반영될 수 있다. |
| 8 | 자동 태그를 붙이는 결과 | 파일의 첫 METADATA 결과에서만 붙이고, 이후 재분석은 태그를 바꾸지 않는다. 처음 한 번 붙여 주고 그 뒤로는 사용자가 관리한다. | (a) 최신 결과가 반영될 때마다 없는 태그만 더한다. 사용자가 지운 태그도 다시 붙는다. (b) 직전 결과와 비교해 새로 나온 그룹만 더한다. 지운 태그는 돌아오지 않지만 이전 결과를 읽어 비교해야 한다. |
| 9 | 병합 API | `POST T/merge`(T는 대상). 본문은 `sourceTagPublicIds`(1~20개, 중복·대상 포함 불가)이고, 대상 Tag의 `If-Match`가 필요하다. 200과 대상 Tag를 반환하며 대상 Tag의 버전은 바뀌지 않는다. | `POST S/tag-merges`가 대상과 원본을 모두 본문으로 받는다(Seafile 방식). 또는 원본 Tag마다 버전을 받아 대조한다. 그 사이 원본 이름이 바뀐 경우까지 막지만 요청이 무거워진다. |
| 10 | 자동 태그 단위 | Magika의 파일 유형 그룹(`document`·`image`·`code`·`archive`·`audio`·`video`·`text`·`executable`·`font` 등) 하나를 태그 하나로 붙인다. `inode`·`unknown`은 붙이지 않는다. | 세부 유형(`pdf`·`docx`·`png`·`python` 등 약 400종)을 붙인다. Tag 목록이 크게 늘어난다. 또는 그룹과 세부 유형을 둘 다 붙인다. |
| 11 | 파일 유형 판별 시점 | 업로드 뒤 METADATA 분석 Worker에서 Magika를 실행한다. 업로드 경로는 그대로지만, 태그가 늦게 붙고 그때 파일 버전이 올라 편집 중 412가 날 수 있다. | 업로드 확정(finalize) 때 실행해 서버 MIME과 태그를 함께 정한다. 파일이 태그를 가진 채 생기지만 업로드 경로에 판별 실행이 들어간다. |
| 12 | 자동 태그가 Tag를 찾는 기준 | Tag에 자동 태그 키(예: `magika:image`)를 두고 키로 찾는다. 이름을 바꿔도 계속 붙는다. 키가 있는 Tag를 삭제하면 그 그룹은 다시 만들지 않으므로, 삭제가 그 그룹의 자동 태그를 끄는 방법이 된다. 이를 위해 삭제된 키 Tag는 보존 정리에서 지우지 않는다. 처음 만들 때 같은 이름의 Tag가 이미 있으면 새로 만들지 않고 그 Tag에 키를 붙인다. 키가 있는 Tag를 병합하면 대상에 키가 없을 때 키를 대상으로 옮긴다. 대상에 키가 있으면 원본의 키는 삭제된 원본에 남아 그 그룹의 자동 태그가 꺼진다. | 이름으로만 찾는다. 열이 늘지 않지만, 이름을 바꾸면 다음 업로드에서 같은 그룹의 Tag가 새로 생기고, 지워도 다시 생겨 끌 수 없다. 병합에서는 Tag 하나가 키를 여러 개 가져 원본의 키를 모두 옮기는 방식(키 테이블이 필요하다)과, 원본의 키를 지우는 방식(다음 업로드에서 원본 그룹의 Tag가 다시 생긴다)도 있다. |
| 13 | 시스템이 만드는 Tag의 이름과 색상 | 이름은 Magika 그룹 값을 그대로 쓴다(`document`, `image`, `code` 등). 색상은 그룹마다 정한 고정값이다. 사용자는 만든 뒤 바꿀 수 있다. | 한국어 표시 이름(문서, 이미지, 코드 등)으로 만든다. 읽기 쉽지만 이름표를 따로 관리해야 하고, 다른 언어 사용자에게도 한국어로 보인다. |

## Seafile 비교

Seafile 13.0의 메타데이터 기반 태그와 비교했고, 차이마다 다음과 같이 정했다. Seafile은 구형 "파일 태그"를 12.0에서 폐기 예고하고 13.0.7부터 막은 뒤, 메타데이터 서버 위에서 계층형 태그로 다시 만들었다.

| 항목 | Seafile 13 | CloudSharp 결정 |
|---|---|---|
| 태그 범위 | 라이브러리(≈ Mount)마다 따로 | Space 전체 공용을 유지한다. PRIVATE Mount에서만 쓰는 태그 이름도 `SPACE_VIEW` 멤버에게 보인다. |
| 계층 | 부모·자식 태그 | v1에서 제외한다. |
| AI 태그 | 사용자가 파일마다 요청하고(LLM), 저장되면 일반 태그 | LLM 요약·태그는 v1에서 뺀다. Magika가 판별한 파일 유형 그룹을 일반 태그로 자동으로 붙이고, 맞는 Tag가 없으면 만든다(TG-08). |
| 병합 | 대상 Tag로 합치기 | TG-06으로 추가한다. |
| 여러 파일 태깅 | 여러 파일의 태그를 한 요청으로 설정 | 후속 기능으로 미룬다. |
| 태그별 파일 수 | 구형 목록에 파일 수 포함 | 제공하지 않는다. |
| 동시성 | 없음(마지막 요청이 이김) | Tag·파일 ETag와 잠금을 유지한다. |
| 그 밖 | JSON 가져오기·내보내기, 태그 일괄 생성·삭제, 라이브러리별 켜기·끄기 | v1에 두지 않는다. |

[Seafile 메타데이터 서버](https://manual.seafile.com/13.0/extension/metadata-server) · [Seafile AI](https://manual.seafile.com/13.0/extension/seafile-ai) · [Seafile Web API](https://seafile-api.readme.io/) · [Seafile 변경 이력](https://plus.seafile.com/wiki/publish/seafile-wiki/5L80/) · [seahub 소스](https://github.com/haiwen/seahub)

## 후속 기능

- **여러 파일 태깅.** Seafile처럼 여러 파일을 골라 태그를 붙이거나 빼는 기능은 v1 뒤로 미뤘다. 방향은 한 Mount 안의 여러 파일에 같은 태그를 더하거나 빼는 연산이다. 더하기·빼기는 순서와 관계없이 결과가 같아 `If-Match` 없이도 다른 사람의 변경을 덮지 않는다. 실제로 바뀐 파일만 버전을 올리고, 전부 성공하거나 전부 실패하게 한다. API 설계가 추가·제거 endpoint를 전체 교체로 합친 결정을 일부 되돌리게 되므로, 도입할 때 API 설계와 함께 정한다. 다른 문서의 후속 항목과 함께 [후속 유즈케이스](../decisions/follow-up-use-cases.md)에 모았다.

## 추가로 정할 항목

- **큰 Tag의 삭제·병합.** TG-05·TG-06은 Tag 변경과 연결 제거·이동을 한 트랜잭션에서 한다(`.llm` 설계). 수십만 파일에 붙은 Tag는 트랜잭션이 길어지고 그동안 연결 행과 Tag 행이 잠긴다. 자동 태그의 그룹 Tag는 Space의 파일 대부분에 붙으므로 먼저 이 경우에 해당한다. P2-08 벤치마크로 시간을 재고, 길면 Tag만 먼저 `DELETED`로 바꾸고 연결은 Worker가 batch로 처리하는 방식을 검토한다. 표시·검색은 이미 `DELETED` Tag의 연결을 무시하므로 보이는 결과는 같지만 "한 트랜잭션" 설계를 바꿔야 한다.
- **연결과 Tag의 보존 기간.** 제거한 연결은 `deleted_at`만 기록하므로 TG-07의 제거와 TG-05·TG-06마다 행이 쌓인다. Tag 도메인 설계는 연결을 존재·삭제로만 관리하고 이력은 AuditEvent에 남긴다고 적었지만, 테이블 설계와 도메인 코드는 `deleted_at`을 쓴다. 제거한 연결을 바로 지울지 보존 기간 뒤에 지울지, `DELETED` Tag는 언제 hard delete할지 정한다. 단, 자동 태그 키가 남은 `DELETED` Tag는 그 그룹을 끈 표시이므로 지우지 않는다(기본값 12).
- **자동 태그 색상표.** 그룹마다 쓸 고정 색상(기본값 13)과, Magika 모델이 새 그룹을 더했을 때 쓸 색상을 `IFileAnalysisAutoTagColorSelector`를 구현할 때 정해 이 문서에 표로 남긴다.
- **자동 태그 다시 켜기.** 키가 있는 Tag를 지우거나, 이미 키가 있는 대상으로 병합하면 그 그룹의 자동 태그가 꺼진다. v1에는 다시 켜는 방법이 없으므로, 필요하면 삭제된 Tag에 남은 키를 지우는 관리 기능을 정한다.
- **감사.** AuditEvent 도메인의 v1 범위에는 태그가 없다. 태그 생성·수정·삭제·병합과 파일 태그 교체를 감사할지 정한다. 기획서의 v1→v2 대응표도 태그 수정의 감사 여부를 이 항목으로 미룬다.
- **이벤트.** TG-05·TG-06이 영향받은 파일마다 `FileTagsChanged`를 남길지 정한다. 남기면 이벤트가 파일 수만큼 늘어난다.
- **Space당 Tag 수.** 상한이 없다. 상한을 둘지 정하고, 두면 생성 거부에 쓸 오류 코드와, 시스템이 만드는 Tag를 상한에 넣을지를 함께 정한다.
- **태그 찾기.** Tag가 많으면 선택 화면이 여러 페이지를 읽어야 한다. TG-01에 이름 접두 조건(`q`)을 둘지 정한다.
- **이름 문자와 정규화.** 이름은 공백만 아니면 제어 문자도 받는다. 콘텐츠 이름처럼 제어 문자를 막을지, Folder 유즈케이스의 NFC 정규화 결정에 맞출지 정한다.
- **색상 표기.** 색상을 보낸 그대로 저장하므로 `#ffaa00`과 `#FFAA00`이 다른 값으로 저장되고 변경으로 판단된다. 대문자로 정규화할지 정한다.

## 검증 기준

- **이름·색상.** 30자 경계와 trim, 대소문자만 다른 이름의 충돌, 자기 이름의 대소문자만 바꾸는 변경, 삭제·병합된 Tag 이름의 재사용, 잘못된 색상의 400을 확인한다. 같은 이름을 동시에 만들면 하나만 201이다.
- **인가.** `SPACE_VIEW`만 있는 사용자의 생성·수정·삭제·병합은 403이 아니라 404다. `TAGS_MANAGE`만 있고 `FILES_WRITE`가 없는 사용자는 TG-07을 할 수 있고, `FILES_WRITE`만 있는 사용자는 404다. `FILES_READ`를 거부한 Mount의 파일은 `TAGS_MANAGE`가 있어도 404다. 보관된 Space에서 조회는 성공하고 변경은 409다. 보관된 Mount에서 TG-07은 409 `MOUNT_ARCHIVED`다.
- **소속.** 다른 Space의 Tag를 경로나 TG-06·TG-07 본문에 넣으면 404이며, 응답의 code·message·details는 없는 Tag와 같다.
- **TG-06.** 원본 연결이 대상으로 옮겨지고, 대상 연결이 이미 있던 파일에서는 원본 연결만 지워진다. 옮긴 연결의 생성자와 시각, 파일 버전과 ETag는 그대로다. 원본은 `DELETED`가 되어 목록·상세·검색에서 사라지고 이름을 다시 쓸 수 있다. 대상 포함·중복·빈 원본 목록은 400, 오래된 대상 ETag는 412, 같은 병합의 반복은 404다. 롤백하면 연결과 원본 Tag가 모두 남는다. 같은 Tag들을 다루는 병합·교체가 동시에 와도 교착되지 않는다. 원본의 자동 태그 키는 대상에 키가 없을 때만 대상으로 옮겨지고, 그 뒤 같은 그룹의 파일에는 대상 Tag가 붙는다. 대상에 키가 있었으면 그 그룹은 더 붙지 않는다. 키가 옮겨져도 대상의 버전과 ETag는 그대로다.
- **TG-07.** 빈 배열은 자동 태그까지 모두 지운다. 유지한 연결의 생성자와 시각은 그대로다. 집합이 바뀌면 파일 버전이 1 오르고, 응답 ETag와 그 뒤 FL-01의 ETag·`updatedAt`이 같다. 순서만 다른 같은 집합은 저장하지 않고 같은 파일 ETag로 200이다. 이름 변경·검사 판정·자동 적용 전에 받은 ETag는 412이고, 같은 파일의 동시 교체·이름 변경은 하나만 성공한다. 응답의 `tags`는 FL-01의 `tags`와 같으며 출처·신뢰도 필드가 없다. 휴지통 처리 중인 조상 아래의 파일은 409다(기본값 6). 자동 태그로 21개가 된 파일에 21개를 그대로 보내면 400이고, 20개 이하로 보내면 성공한다.
- **TG-05.** 연결이 Tag 삭제와 함께 제거되고, 롤백하면 둘 다 남는다. 연결된 파일의 버전과 ETag는 그대로다. TG-07·TG-08과 경합해도 `DELETED` Tag에 삭제되지 않은 연결이 남지 않는다. 삭제한 Tag는 목록·상세·검색·표시에서 사라진다. 자동 태그 키가 있는 Tag를 지운 뒤에는 같은 그룹의 파일이 올라와도 Tag가 다시 생기거나 붙지 않는다.
- **TG-08.** 같은 분석의 재처리는 아무것도 바꾸지 않는다. 사용자가 붙인 연결은 그대로이고, 파일 유형 그룹의 연결만 더하며 어떤 연결도 지우지 않는다. 그룹에 맞는 Tag가 없으면 생성자 없이 그룹 값을 이름으로 가진 Tag가 하나만 생기고, 같은 Space에서 같은 그룹 파일을 동시에 처리해도 Tag가 중복되지 않는다. 이름을 바꾼 키 Tag에도 계속 붙는다. 같은 이름의 Tag가 이미 있으면 새로 만들지 않고 그 Tag에 키를 붙이며, 그 Tag의 버전과 `updatedAt`은 그대로다. 그 Tag에 다른 그룹의 키가 있으면 붙이지 않는다. 이름 변경과 키 붙이기가 동시에 와도 키가 사라지지 않는다. `inode`·`unknown` 파일에는 태그가 붙지 않는다. 붙인 연결에는 생성자가 없고 사용자가 TG-07로 지울 수 있다. 태그를 붙이면 파일 버전이 오른다. 사용자가 20개를 붙인 파일에도 붙어 21개가 된다. 늦게 끝난 이전 실행과 첫 결과 이후의 재분석은 태그를 바꾸지 않는다(기본값 7·8). 적용이 실패하면 분석 완료도 롤백된다.
- **목록.** 기본 정렬(`CREATED_AT` 내림차순)과 `sort`·`direction`의 모든 조합, PublicId tie-breaker, `limit` 경계를 확인한다. 페이지 사이에 추가·삭제·병합·이름 변경이 있어도 이어서 읽고, 다른 `sort`·`direction`이나 다른 Space에 재사용한 cursor는 400이다. `DELETED` Tag는 나오지 않고, 항목에 파일 수가 없다.
- **멱등성.** 같은 키·입력의 재시도는 최초 201 본문·`Location`·ETag를 재생하고, 다른 입력은 409다. 롤백된 요청은 멱등 기록을 남기지 않는다. [기존 Tag 도메인 테스트](../../tests/CloudSharp.Core.Tests/Domain/Tags/TagTests.cs)
