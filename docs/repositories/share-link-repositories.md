# Share Link Repository

Share Link 유즈케이스(SH-01~14)가 요구하는 포트를 모아 정리한 저장소 계약이다. `share_links`를 읽고 쓰는 PostgreSQL 포트(RP-82~94)와 공유 다운로드 grant를 담는 Redis 포트의 계약을 정하고, 다른 문서가 계약을 정한 재사용 포트와 아직 Core 포트가 없는 요구를 함께 적는다. [Share Link 유즈케이스](../use-cases/share-link-use-cases.md#core-구현-계약) · [share_links 테이블](../../.llm/database/transfer-sharing.md#share_links) · [ShareLink 도메인](../../.llm/domains/share-link.md) · [공통 Repository 계약](persistence-repositories.md#공통-계약)

PostgreSQL 포트(RP-82~94)는 모두 구현해 [AddPostgreSqlPersistence](../../src/CloudSharp.Infrastructure/Persistence/DbContext/PersistenceServiceCollectionExtensions.cs)에 scoped로 등록했다. [쓰기 단계에서 보류한 항목](#쓰기-단계에서-보류한-항목)에 조회 연동 검증 결과와 인덱스 결정을 기록했다.

`.llm` 설계와 유즈케이스 문서가 정하지 않아 이 문서에서 정한 동작에는 "(기본값 N)"을 붙이고 [저장소 기본값](#저장소-기본값)에 고르지 않은 대안과 함께 모았다. 모두 확정했다. 유즈케이스 문서의 기본값은 "공유 기본값 N"으로 구분해 적는다.

## 유즈케이스별 포트

| 유즈케이스 | 트랜잭션·잠금 | 포트 호출 순서 | DI에 없는 포트 |
|---|---|---|---|
| SH-01 목록 | 없음 | RP-83 | 없음 |
| SH-02 생성 | 쓰기 트랜잭션, RP-29 공유 | 트랜잭션 전에 비밀번호 해시와 token 발급 → RP-29 → RP-12 → RP-04 → 폴더면 RP-30·31, 파일이면 RP-39·40 → RP-84 → 저장 | 없음 |
| SH-03 상세 | 없음 | RP-82 | 없음 |
| SH-04 정책 변경 | 쓰기 트랜잭션, RP-29 공유 | 트랜잭션 전에 새 비밀번호 해시 → RP-29 → RP-12 → RP-82 → 바뀌었으면 RP-85 → 저장 | 없음 |
| SH-05 비활성화 | 쓰기 트랜잭션. Mount를 잠그지 않음 | RP-82 → 바뀌었으면 RP-85 → 저장 | 없음 |
| SH-06 다시 활성화 | 쓰기 트랜잭션, RP-29 공유 | RP-29 → RP-12 → RP-82 → 바뀌었으면 RP-85 → 저장 | 없음 |
| SH-07 폐기 | 쓰기 트랜잭션. Mount를 잠그지 않음 | RP-82 → 끝난 링크가 아니면 RP-85 → 저장 | 없음 |
| SH-08 공개 검증 | 없음 | token 해시 → RP-86 → 비밀번호 확인 → 파일 링크면 RP-40 → RP-38 → RP-90 | 없음 |
| SH-09 공개 탐색 | 없음 | token 해시 → RP-86 → 비밀번호 확인 → 하위 폴더를 지정했으면 RP-30 → RP-31 → RP-46 → 페이지에 파일이 있으면 RP-40 → RP-38 → RP-90 | 없음 |
| SH-10 grant 발급 | 없음 | token 해시 → RP-86 → 비밀번호 확인 → 링크 정책 → RP-39 → RP-40 → `PREVIEW`면 RP-38 → 저장소 객체 확인 → token 발급 → grant 저장 → RP-90 | 저장소 객체 확인, grant 저장소 |
| SH-11 스트림 검사 | 없음 | RP-87 → RP-39(내부 ID) → RP-40 → 첫 `DOWNLOAD` 요청이면 시도 표시 → 처음 표시했으면 RP-88 | grant 저장소 |
| SH-11 완료 집계 | 없음 | `DOWNLOAD`면 완료 표시 → 처음 표시했으면 RP-89 | grant 저장소 |
| SH-12 만료 처리 | 조회는 트랜잭션 밖, 링크마다 쓰기 트랜잭션 | RP-91 → 링크마다 RP-85 → 저장 | 없음 |
| SH-13 영구 삭제 폐기 | TR-06의 PURGE 트랜잭션 | 항목을 `PURGED`로 바꾼 뒤 RP-92가 폐기와 감사 등록 → TR-06이 저장 | 없음 |
| SH-14 끝난 링크 정리 | 쓰기 트랜잭션 | RP-93 | 없음 |
| TR-09 항목 정리 | TR-09의 쓰기 트랜잭션 | RP-80 → RP-94 → RP-81 → 저장 | 없음 |

앞 단계에서 끝나면 뒤의 포트를 부르지 않는다.

- 공개 요청(SH-08~10)은 token 형식이 틀리면 RP-86을 부르지 않고 404로 끝난다. 접근 시각(RP-90)은 성공한 요청만 갱신한다.
- SH-04~07은 버전이 `If-Match`와 다르거나, 끝난 링크이거나, 바뀐 것이 없으면 RP-85를 부르지 않고 저장도 하지 않는다.
- SH-12는 저장 결과가 `PRECONDITION_FAILED`이면 그 링크만 건너뛰고, 그 밖의 실패에서는 batch를 멈춘다.
- TR-06은 `PURGED`로 확정한 항목이 없으면 RP-92를 부르지 않는다.

표의 마지막 열은 호출에 필요한 포트의 등록 여부만 나타낸다. [ShareGrantStreamPolicy](../../src/CloudSharp.Core/UseCases/Downloads/ShareGrantStreamPolicy.cs)와 Worker 등 호출부의 연결 상태는 [남은 연동 작업](#남은-연동-작업)을 참고한다.

## 저장소 계약

모두 [ShareLinks 포트 폴더](../../src/CloudSharp.Core/Abstractions/Persistence/ShareLinks)에 있다.

| ID | 작업·Core 포트 | 주요 호출 경로·입력 | 결과와 계약 | 현황 |
|---|---|---|---|---|
| RP-82 | 관리 링크 조회 · [IShareLinkReader](../../src/CloudSharp.Core/Abstractions/Persistence/ShareLinks/IShareLinkReader.cs) `ReadAsync` | SH-03, SH-04~07(트랜잭션 안) · Mount 내부 ID, 링크 PublicId | 링크, 대상의 PublicId·이름·상태, 생성자의 PublicId·표시명을 `ShareLinkReadSnapshot`으로 읽는다. 지정 Mount에 없으면 `null`이다. 링크·대상의 상태로 거르지 않는다. | 구현 · 등록 |
| RP-83 | 관리 목록 조회 · [IShareLinkListReader](../../src/CloudSharp.Core/Abstractions/Persistence/ShareLinks/IShareLinkListReader.cs) `ReadPageAsync` | SH-01 · `ShareLinkListCriteria`(Mount 내부 ID, 기준 시각, 상태 집합, 대상 PublicId, 생성자 내부 ID, cursor, 한도 1~100, 방향) | 조건에 맞는 링크를 [목록 정렬](#관리-조회-rp-8283)대로 한 페이지 읽어 `ShareLinkReadPage`로 반환한다. 항목은 RP-82와 같은 snapshot이다. 잘못된 cursor는 `CURSOR_INVALID`다. | 구현 · 등록 |
| RP-84 | 링크 등록 · [IShareLinkWriter](../../src/CloudSharp.Core/Abstractions/Persistence/ShareLinks/IShareLinkWriter.cs) `AddAsync` | SH-02 · 활성 트랜잭션, 새 `ShareLink` | 내부 ID를 먼저 발급받아 행을 등록하고 그 ID를 반환한다. `ShareLinkCreated`를 수집한다. | 구현 · 등록 |
| RP-85 | 링크 변경 등록 · 같은 포트 `UpdateAsync` | SH-04~07·12, RP-92 · 활성 트랜잭션, 변경한 `ShareLink`, 관찰한 버전 | 정책·상태·버전 열의 변경을 등록하고 이벤트를 수집한다. 다운로드 수와 접근 시각은 쓰지 않는다. | 구현 · 등록 |
| RP-86 | token으로 접근 조회 · [IShareLinkAccessReader](../../src/CloudSharp.Core/Abstractions/Persistence/ShareLinks/IShareLinkAccessReader.cs) `FindByTokenHashAsync` | SH-08~10 · token 해시 | 링크, Space·Mount 상태, 공유 대상과 조상 사슬을 `ShareLinkAccessSnapshot`으로 읽는다. 미등록 해시는 `null`이다. 상태로 거르지 않는다. | 구현 · 등록 |
| RP-87 | 내부 ID로 접근 조회 · 같은 포트 `FindByIdAsync` | SH-11 · 링크 내부 ID | RP-86과 같은 snapshot이다. 없는 ID는 `null`이다. | 구현 · 등록 |
| RP-88 | 시도 수 증가 · [IShareLinkDownloadCounter](../../src/CloudSharp.Core/Abstractions/Persistence/ShareLinks/IShareLinkDownloadCounter.cs) `IncrementAttemptAsync` | SH-11 · 링크 내부 ID | `download_attempt_count`를 1 올린다. | 구현 · 등록 |
| RP-89 | 완료 수 조건부 증가 · 같은 포트 `TryIncrementCompletedAsync` | SH-11 · 링크 내부 ID | 완료 수가 시도 수와 한도보다 작을 때만 1 올리고 `true`를 반환한다. 조건에 맞지 않으면 `false`다. | 구현 · 등록 |
| RP-90 | 접근 시각 갱신 · 같은 포트 `TouchAccessAsync` | SH-08~10 · 링크 내부 ID, 접근 시각 | 첫 접근이거나 마지막 기록에서 5분 이상 지났을 때만 `last_accessed_at`을 바꾼다. 바꾸지 않아도 성공이다. | 구현 · 등록 |
| RP-91 | 만료 대상 조회 · [IShareLinkMaintenanceReader](../../src/CloudSharp.Core/Abstractions/Persistence/ShareLinks/IShareLinkMaintenanceReader.cs) `ReadDueAsync` | SH-12 · 기준 시각, batch 크기 | 저장 상태가 `ACTIVE`·`DISABLED`이고 `expires_at <= now`인 링크를 만료 시각, 내부 ID 순서로 batch 크기까지 읽는다. | 구현 · 등록 |
| RP-92 | 영구 삭제 대상 폐기 · [IShareLinkRevoker](../../src/CloudSharp.Core/Abstractions/Persistence/ShareLinks/IShareLinkRevoker.cs) `RevokeForPurgedTargetsAsync` | SH-13(TR-06) · 활성 트랜잭션, 대상 집합, 기준 시각 | 유효한 `ACTIVE`·`DISABLED` 링크를 `Revoke(now, TargetPurged)`로 바꿔 RP-85로 등록하고 폐기한 링크마다 감사를 등록한다. `Result`를 반환한다. | 구현 · 등록 |
| RP-93 | 끝난 링크 삭제 · [IShareLinkCleaner](../../src/CloudSharp.Core/Abstractions/Persistence/ShareLinks/IShareLinkCleaner.cs) `DeleteEndedAsync` | SH-14 · 활성 트랜잭션, 기준 시각, batch 크기 | 보존 기간이 지난 `REVOKED`·`EXPIRED` 링크를 batch 크기까지 지우고 지운 수를 반환한다. | 구현 · 등록 |
| RP-94 | 영구 삭제 항목의 링크 삭제 · 같은 포트 `DeleteForPurgedContentAsync` | TR-09 · 활성 트랜잭션, `purged_at` 기준 시각 | `purged_at`이 기준 시각 이전이거나 같은 `PURGED` 항목을 대상으로 하는 링크를 상태와 관계없이 모두 지운다. | 구현 · 등록 |

SH-14와 TR-09는 같은 `IShareLinkCleaner`에서 각각 RP-93과 RP-94를 호출한다.

## 관리 조회 (RP-82·83)

- **일관성.** 링크, 대상, 생성자를 한 번의 추적 없는 조회로 읽는다. 응답의 버전과 필드가 같은 snapshot에서 나와야 ETag가 맞다. SH-04~07은 트랜잭션 안에서 같은 포트를 부르며, 행을 잠그지 않고 RP-85의 버전 확인으로 경합을 막는다.
- **대상과 생성자.** 대상은 `directory_entries`에서 상태와 관계없이 읽는다. 휴지통에 있거나 영구 삭제된 대상도 이름과 상태를 보여 준다. 대상과 생성자는 RESTRICT 외래 키로 남아 있으므로 항상 있다. 표시명은 `null`일 수 있으며 저장값을 그대로 담는다.
- **Location.** Space와 Mount의 PublicId를 함께 읽어 `ShareLink.Location`을 채운다(기본값 1).
- **유효 상태 조건.** 상태 집합은 저장 상태가 아니라 `ShareLinkListCriteria.Now`를 기준으로 한 [유효 상태](../use-cases/share-link-use-cases.md#상태)다. 만료 시각과 같은 순간부터 `EXPIRED`다. Core가 생략 기본값(`ACTIVE`·`DISABLED`)을 채우므로 빈 집합은 오지 않는다.

| 요청 상태 | 담는 행 |
|---|---|
| `ACTIVE`, `DISABLED` | 저장 상태가 같고, `expires_at`이 없거나 `Now`보다 뒤 |
| `EXPIRED` | 저장 상태가 `EXPIRED`이거나, `ACTIVE`·`DISABLED`이면서 `expires_at <= Now` |
| `REVOKED` | 저장 상태가 `REVOKED` |

- **상태별로 나눠 읽는다(기본값 2).** 위 표의 유효 상태마다 `limit + 1`건을 정렬 순서대로 읽어 한 문장에서 합치고, 합친 결과를 다시 `limit + 1`건으로 자른다. 상태 조건을 `OR`로 묶으면 인덱스 순서를 쓰지 못해 Mount의 링크를 모두 읽는다. 대상, 생성자, Space·Mount는 페이지를 자른 뒤에 조인한다. `EXPIRED`는 저장 상태가 `EXPIRED`인 행과 만료 시각만 지난 행을 따로 읽는다.
- **대상·생성자 조건.** 대상 PublicId는 지정 Mount의 파일·폴더로만 해석한다. 없거나 다른 Mount의 항목이면 빈 페이지다. 생성자는 내부 ID로 비교한다.
- **정렬과 cursor.** `created_at`, `public_id` 순서이며 둘에 같은 방향을 적용한다. 위치 토큰은 공용 [KeysetCursor](../../src/CloudSharp.Infrastructure/Persistence/Repositories/KeysetCursor.cs)에 두 값을 담는다. cursor 조건은 행 값 비교 `(created_at, public_id) < (x, y)`(오름차순은 `>`)로 두어 cursor 앞의 행을 읽지 않는다. 정렬 시각이 없는 토큰도 `CURSOR_INVALID`다. 방향과 조건은 토큰에 담지 않으며, 요청자·조건에 묶어 서명하는 일은 API가 맡는다.
- **페이지.** `limit + 1`건을 읽어 다음 행이 있을 때만 마지막 반환 행으로 `NextCursor`를 만든다. 목록의 인덱스는 기본값 2를 따른다.

## 공개 접근 조회 (RP-86·87)

- **한 문장으로 읽는다.** 공개 요청과 스트림의 Range 요청마다 부르므로 링크, Space·Mount, 대상, 조상 사슬을 한 SQL 문장으로 읽는다. [FileAccessReader](../../src/CloudSharp.Infrastructure/Persistence/Repositories/Files/FileAccessReader.cs)(RP-39)와 같은 재귀 조회를 링크에서 시작하는 형태다. RP-86은 `ux_share_links_token_hash`로, RP-87은 기본 키로 링크를 찾는다.
- **상태로 거르지 않는다.** 폐기·만료된 링크, `DELETING`·`DELETED` Space, 휴지통에 있는 대상도 그대로 반환한다. 유효 상태 → Space 상태 → 비밀번호 → 대상 상태 순서의 판정과 404 마스킹은 Core가 맡는다. 저장소가 먼저 거르면 비밀번호를 모르는 방문자가 대상 상태를 알 수 있다.
- **링크.** 정책, 버전, 비밀번호 해시와 함께 다운로드 수와 접근 시각을 최신 값으로 담는다. SH-10은 완료 수로 한도를, SH-11은 버전으로 정책 변경을 판정한다. 이 조회를 캐시하지 않는다.
- **대상과 조상.** `Target`은 공유 대상 자신이다. `Ancestors`는 대상의 부모부터 최상위 폴더까지이며, 대상이 최상위에 있으면 빈 목록이다. 폴더 링크에서도 공유 root는 `Ancestors`에 넣지 않는다. 사슬이 100개 안에서 최상위로 끝나지 않으면 RP-31·39처럼 `InvalidOperationException`을 던진다.
- **파일.** 파일 링크는 `File`에 RP-39와 같은 도메인 snapshot을 담고, 폴더 링크는 `null`이다. SH-08은 이 값으로 접근 판정을 하므로 파일을 다시 읽지 않는다.
- token 해시와 비밀번호 해시는 예외 메시지와 로그에 남기지 않는다.

## 변경 등록과 폐기 (RP-84·85·92)

[ShareLinkWriter](../../src/CloudSharp.Infrastructure/Persistence/Repositories/ShareLinks/ShareLinkWriter.cs)와 [ShareLinkRevoker](../../src/CloudSharp.Infrastructure/Persistence/Repositories/ShareLinks/ShareLinkRevoker.cs)가 구현한다. 세 메서드 모두 활성 트랜잭션이 없으면 `InvalidOperationException`을 던진다. 저장은 호출한 유즈케이스가 `IUnitOfWork`에 요청한다.

- **버전.** RP-85는 관찰한 버전을 EF 동시성 원본 값으로 둔다. 다른 변경이 먼저 커밋했으면 저장할 때 `PRECONDITION_FAILED`다.
- **한도.** 완료 수보다 작은 한도는 Core가 먼저 거부한다. 그 사이 완료 수가 늘어 `chk_share_links_limit`을 위반하면 UnitOfWork가 `SHARE_DOWNLOAD_LIMIT_TOO_SMALL`로 바꾼다.
- **별도로 갱신하는 열.** 다운로드 수와 `last_accessed_at`은 UPDATE에 넣지 않는다. 조회와 저장 사이에 RP-88~90이 바꾼 값을 보존한다.
- **RP-92의 범위.** 대상을 Space·Mount별로 묶어 링크를 내부 ID 순서로 읽는다. 만료 시각이 지난 링크는 이미 끝난 것으로 보고 건드리지 않으며, SH-12가 `EXPIRED`로 바꾼다. 같은 트랜잭션에서 대상이 다시 들어와도 이미 폐기한 링크는 다시 바꾸지 않는다.
- **RP-92의 감사(기본값 7).** RP-92 구현이 실제로 폐기한 링크마다 시스템 행위자의 감사 한 건을 같은 트랜잭션에 등록한다. [공유 기본값 16](../use-cases/share-link-use-cases.md#공유-기본값)에 따라 Space·Mount, 링크 PublicId, 대상 유형·PublicId와 결과를 기록한다. 같은 대상의 반복 호출과 이미 끝난 링크에는 감사가 추가되지 않는다.
- **저장과 롤백.** TR-06은 RP-92의 `Result`를 확인하고 저장한다. 감사 등록이나 저장에 실패하면 같은 트랜잭션의 업무 변경, Outbox와 감사가 함께 롤백된다.
- **RP-92의 변경 감지.** RP-85는 등록할 때마다 추적 중인 행을 찾으며, 이때 EF가 추적 중인 모든 행의 변경을 다시 비교한다. 링크마다 부르면 비용이 링크 수의 제곱으로 늘어 PURGE 트랜잭션이 길어진다. RP-85가 바꾼 열을 직접 표시하므로 RP-92는 폐기하는 동안 EF의 자동 변경 감지를 끄고, 끝나거나 실패하면 이전 설정으로 되돌린다. 저장할 때의 변경 감지는 그대로다.
- **이벤트.** 실제로 바뀐 링크마다 한 건을 수집한다. [ShareLink 이벤트 저장 경로](../events/share-link-events.md#저장-경로)

## 집계와 접근 시각 (RP-88~90)

- **트랜잭션을 요구하지 않는다.** 공개 요청과 스트림은 트랜잭션을 열지 않는다. 유즈케이스 문서의 "쓰기 포트를 트랜잭션 밖에서 호출하면 programmer error" 규칙은 이 포트에 적용하지 않는다. 메서드마다 조건을 담은 UPDATE 한 문장으로 끝내며, 값을 먼저 읽고 쓰지 않는다.
- **버전 밖의 값.** `version`과 `updated_at`을 바꾸지 않고 이벤트도 남기지 않는다. 그래서 다운로드가 진행되어도 관리자의 ETag가 유지된다.

| 메서드 | 바꾸는 조건 |
|---|---|
| RP-88 시도 수 | 링크 내부 ID만 확인 |
| RP-89 완료 수 | `download_completed_count < download_attempt_count`이고, `max_download_count`가 없거나 완료 수보다 큼 |
| RP-90 접근 시각 | `last_accessed_at`이 없거나 `접근 시각 - 5분` 이전이거나 같고, `created_at`이 접근 시각보다 늦지 않음(기본값 4) |

- **경합.** 같은 링크의 UPDATE는 행 잠금으로 줄을 서고, 뒤에 실행된 문장은 최신 값으로 조건을 다시 본다. 그래서 동시에 끝난 스트림이 있어도 완료 수는 한도에서 멈추고 CHECK를 어기지 않는다.
- **링크 상태.** 조건에 링크 상태를 넣지 않는다. 폐기 직전에 시작한 전송이 끝나면 완료 수에 들어간다.
- **없는 링크.** 그 사이 정리되어 바뀐 행이 없으면 RP-88·90은 성공, RP-89는 `false`다(기본값 3).
- **실패.** 알려진 가용성 장애는 `DEPENDENCY_UNAVAILABLE`로 반환한다. 호출자는 결과를 무시하고 응답과 전송을 계속한다. 예외는 호출자까지 전파되므로 가용성 장애를 예외로 던지면 안 된다.

## 만료 대상 조회와 정리 (RP-91·93·94)

- **RP-91**은 Space·Mount·대상의 상태와 관계없이 읽으며 행을 점유하지 않는다. `idx_share_links_expiration`을 쓴다. 조회와 링크별 저장 사이의 사용자 변경은 RP-85의 버전 확인으로 걸러진다. RP-82처럼 `Location`을 채운다(기본값 1).
- **RP-93**은 저장 상태가 `REVOKED`이고 `revoked_at <= cutoff`이거나, `EXPIRED`이고 `expires_at <= cutoff`인 행만 지운다. SH-14가 현재 시각에서 90일을 뺀 값을 `cutoff`로 넘긴다. 만료 시각이 지났어도 저장 상태가 `ACTIVE`·`DISABLED`이면 SH-12가 `EXPIRED`로 바꿀 때까지 남긴다. 한 번 부르면 batch 하나만 지우고, 남은 행은 다음 실행에서 지운다. 지우는 순서와 인덱스는 기본값 5를 따른다.
- **RP-94**는 파일 대상과 폴더 대상을 두 문장으로 나눠 지운다. 링크 행이 파일·폴더 행을 RESTRICT로 참조하므로 TR-09는 이 포트를 RP-81보다 먼저 부른다. 90일 보존은 적용하지 않는다. [Trash 정리 순서](trash-repositories.md#완료-작업과-영구-삭제-항목-정리)
- RP-93·94는 활성 트랜잭션이 필요하고, 없으면 `InvalidOperationException`을 던진다. 집합 단위 DELETE를 바로 실행하므로 저장을 요청하지 않아도 된다. 실패하면 호출자가 트랜잭션을 롤백한다. 링크 삭제는 이벤트를 남기지 않는다.

## 공유 다운로드 grant 저장소 (Redis)

Download(P2-06)에서 사용자와 공유 링크의 grant를 [DownloadGrant 설계](../../.llm/domains/download-grant.md)의 공통 `IDownloadGrantStore`로 통합한다(기본값 8). Redis 포트에는 RP 번호를 붙이지 않는다.

현재 Core에는 [IShareDownloadGrantStore](../../src/CloudSharp.Core/Abstractions/Persistence/ShareLinks/IShareDownloadGrantStore.cs)가 있고 두 표시 메서드가 `Guid grantId`를 받는다. 아래 표는 통합 후 계약이다. 포트 전환, Redis 구현과 DI 등록은 P2-06에서 진행한다.

| 메서드 | 쓰는 유즈케이스 | 계약 |
|---|---|---|
| `StoreAsync` | SH-10, 사용자 grant 발급 | [token 해시로 만든 key](../../.llm/database/README.md#download-grant)에 GrantId, SubjectType(`USER`·`SHARE_LINK`), SubjectId, 파일 내부 ID·PublicId, 용도, 정책 버전, 발급·만료 시각을 저장한다. 공유 grant의 SubjectId는 링크 내부 ID, 정책 버전은 발급 당시 링크 버전이다. TTL은 만료 시각(기본 발급 후 5분)에 맞춘다. SH-10은 저장 실패 시 503으로 끝난다. |
| `FindByHashAsync(TokenHash)` | Download 스트림 | grant와 집계 표시를 함께 읽는다. 없으면 성공 값 `null`이다. |
| `RemoveAsync(TokenHash)` | Download | 해당 grant 본문과 표시를 한 key에서 함께 제거한다. |
| `TryMarkAttemptAsync(TokenHash)` | SH-11 | 시도 표시를 원자적으로 남긴다. 처음 남긴 호출만 `true`이며, 그 호출만 RP-88을 부른다. |
| `TryMarkCompletionAsync(TokenHash)` | SH-11 | 완료 표시를 같은 방식으로 남긴다. `true`를 받은 호출만 RP-89를 부른다. |

- **표시할 key(기본값 9).** Download 스트림이 조회에 쓴 `TokenHash`와 시도 표시 여부를 `ShareGrantStreamContext`에 담아 SH-11에 전달한다. 시도·완료 표시는 그 해시로 찾은 grant 본문에 기록한다. GrantId는 본문의 식별자로 유지한다. 저장소는 token 원문을 받지 않는다.
- **표시와 만료(기본값 6).** 표시를 남겨도 최초 만료 시각은 그대로다. 만료·제거됐거나 저장한 적 없는 key에는 두 메서드 모두 새 key를 만들지 않고 `false`를 반환한다.
- **표시 뒤의 실패.** 표시를 남긴 뒤 RP-88·89가 실패하면 그 다운로드는 집계에서 빠진다. 다시 세지 않는다. 집계 실패가 전송을 막지 않는다는 규칙에 따른 결과다.

## 이 문서 밖의 포트

Share Link 유즈케이스가 쓰지만 다른 문서가 계약을 정하는 포트다.

| 포트 | 쓰는 유즈케이스 | 계약을 정하는 곳 | 현황 |
|---|---|---|---|
| RP-04 `IUserRepository` | SH-02(응답의 `createdBy`) | [User Repository](user-repositories.md) | 구현 |
| RP-12 `ISpaceAuthorizationReader` | SH-02·04·06(최신 Space 상태) | [Space Repository](space-repositories.md#저장소-계약) | 구현 |
| RP-29 `IContentTreeLock` | SH-02·04·06(Mount 공유 잠금과 상태) | [Folder Repository](folder-repositories.md#저장소-계약) | 구현 |
| RP-30 `IFolderReader`, RP-31 `IFolderAncestryReader` | SH-02(폴더 대상), SH-09(지정한 하위 폴더) | [Folder Repository](folder-repositories.md#저장소-계약) | 구현 |
| RP-38 `IFileAnnotationReader` | SH-08·09(미리보기 가용 값), SH-10(`PREVIEW` 발급) | [File Repository](file-repositories.md#저장소-계약) | 태그 projection 구현 · 분석 projection 후속 |
| RP-39 `IFileAccessReader` | SH-02·10(`FindByPublicIdAsync`), SH-11(`FindByIdAsync`) | [File Repository](file-repositories.md#저장소-계약) | 구현 |
| RP-40 `IMalwareScanPolicyReader` | SH-02·08~11 | [File Repository](file-repositories.md#저장소-계약) | `Default` 반환 · 설정 저장소 후속 |
| RP-46 `IActiveContentChildrenReader` | SH-09 | [Content Repository](content-repositories.md#저장소-계약) | 구현 |
| [IFileStorageObjectChecker](../../src/CloudSharp.Core/Abstractions/Storage/IFileStorageObjectChecker.cs) | SH-10(저장소 객체 존재 확인) | [Share Link 유즈케이스](../use-cases/share-link-use-cases.md#공개-다운로드-grant-발급-sh-10) | 구현 없음 |
| `ITokenIssuer` | SH-02(공유 token), SH-10(grant token) | [Core 계약](../../src/CloudSharp.Core/Common/Tokens/ITokenIssuer.cs) | 구현 |
| `ITokenHasher` | SH-08~10 | [Core 계약](../../src/CloudSharp.Core/Common/Tokens/ITokenHasher.cs) | 구현 |
| `IPasswordHasher` | SH-02·04(해시), SH-08~10(확인) | [Core 계약](../../src/CloudSharp.Core/Abstractions/Auth/IPasswordHasher.cs) | 구현 |
| `ITransactionExecutor` | SH-02·04~07·12·14 | [트랜잭션 계약](../../src/CloudSharp.Infrastructure/Persistence/Transactions/README.md) | 구현 |
| `IUnitOfWork` | SH-02·04~07·12 | [트랜잭션 계약](../../src/CloudSharp.Infrastructure/Persistence/Transactions/README.md) | 구현 |
| `IClock` | SH-01~12·14 | [공통 시간 정책](../../.llm/common/time.md) | 구현 |
| Mount 인가 서비스(RP-23·12) | SH-01~07의 [Mount 인가 필터](../../src/CloudSharp.Api/Endpoints/Mounts/MountAuthorizationFilter.cs) | [Mount Repository](mount-repositories.md#저장-선행-조건과-트랜잭션) | 구현 · endpoint와 함께 연결 |
| `IIdempotencyStore` | SH-02의 endpoint 필터 | [Idempotency-Key 사용법](../../src/CloudSharp.Api/README.md#idempotency-key) | 구현 · endpoint와 함께 연결 |

RP-38의 분석 projection이 없는 동안에는 어떤 파일의 미리보기 상태도 `AVAILABLE`이 되지 않는다. 그래서 포트를 모두 연결해도 `previewAvailable`은 항상 false이고 `PREVIEW` grant는 409 `PREVIEW_UNSUPPORTED`다.

## Core 포트가 없는 요구

유즈케이스 문서가 정했지만 받을 포트가 아직 없다. 유즈케이스 생성자에도 없으므로 포트를 만들 때 Core 코드를 함께 바꿔야 한다.

| 요구 | 쓰는 유즈케이스 | 근거 | 남은 일 |
|---|---|---|---|
| 관리 작업의 감사 기록 | SH-02, SH-04~07 | [공유 기본값 16](../use-cases/share-link-use-cases.md#공유-기본값) | 실제로 바뀐 경우에만 업무 변경과 같은 트랜잭션에 한 건씩 등록하는 포트가 필요하다. 공통 감사 포트는 P3-10에서 만든다. 휴지통은 전용 포트(RP-78·79)를 먼저 두었다. |
| 공개 요청 제한 | SH-08~10 | [공유 기본값 14](../use-cases/share-link-use-cases.md#공유-기본값) | 비밀번호 실패는 IP와 token 해시로, 미등록 token과 성공한 요청은 IP로 세는 제한 저장소가 필요하다. 장애에서는 503으로 거부한다. Core 포트로 둘지 API 필터로 둘지 정해야 한다. |

## 저장소 기본값

`.llm` 설계와 유즈케이스 문서가 정하지 않아 이 문서에서 정한 저장소 동작이다. 모두 확정했다. 기본값 2~6은 [전송·공유 테이블](../../.llm/database/transfer-sharing.md#share_links), [ShareLink 도메인](../../.llm/domains/share-link.md), [DownloadGrant 도메인](../../.llm/domains/download-grant.md)과 [Share Link 유즈케이스](../use-cases/share-link-use-cases.md#공유-기본값) 중 관련된 문서에 반영했다.

| #   | 항목                 | 결정                                                                                                                                                                                                                                        | 고르지 않은 대안                                                                                              |
| --- | ------------------ | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------ |
| 1   | 조회한 링크의 `Location` | RP-82·91이 Space와 Mount의 PublicId를 함께 읽어 채운다. 이미 RP-92가 이렇게 한다.                                                                                                                                                                            | 비워 둔다. 동작은 같지만, 저장할 때 이벤트 수집기가 이벤트마다 Space와 Mount를 따로 조회한다. SH-12 batch에서는 링크마다 두 번씩 늘어난다.             |
| 2   | 목록 인덱스             | 기존 `idx_share_links_listing` `(mount_id, status, created_at DESC, id DESC)`을 유효 상태마다 읽어 합친다. 인덱스의 동률 기준은 `id`이고 정렬은 `public_id`라서 생성 시각이 같은 행만 다시 정렬한다. 링크 2만 개 Mount의 첫 페이지가 6,371버퍼에서 약 460버퍼로 줄었다. [SQL 벤치마크](../../benchmarks/sql/README.md#share-link-포트) | `(mount_id, created_at, public_id)` 인덱스를 더한다. 첫 페이지는 비슷하게 줄지만, 쿼리를 그대로 두면 중간 페이지는 3,576버퍼가 남고 대상 조건과 링크가 적은 Mount는 나아지지 않는다. 링크 20만 개에 9.8MB인 인덱스의 쓰기 비용도 생긴다. |
| 3   | 없는 링크의 집계          | 바뀐 행이 없으면 RP-88·90은 성공, RP-89는 `false`로 본다. 링크가 정리된 뒤 끝난 전송은 오류가 아니다.                                                                                                                                                                     | 실패로 반환한다. 호출자가 결과를 무시하므로 동작은 같고 로그만 늘어난다.                                                              |
| 4   | 접근 시각의 하한          | RP-90은 접근 시각이 `created_at`보다 이르면 바꾸지 않는다. 노드의 시계가 어긋나면 생성 직후의 접근이 생성 시각보다 이를 수 있다. `ShareLink.Reconstitute`는 그런 행에 예외를 던지고 DB에는 이를 막는 CHECK가 없다. 한 번 저장되면 그 링크는 관리 조회와 공개 접근 모두 실패한다.                                                     | (a) `created_at`으로 올려 저장한다. (b) 도메인 복원에서 이 검사를 없앤다.                                                    |
| 5   | 끝난 링크의 삭제 순서와 인덱스  | 상태 시각, 내부 ID 순서로 batch만큼 고른 뒤 지운다. [벤치마크 결과](#쓰기-단계에서-보류한-항목)에 따라 `revoked_at` 부분 인덱스 추가는 보류한다.                                                                                                     | 처음부터 인덱스를 더한다. 가끔 도는 정리 작업을 위해 폐기할 때마다 쓰기 비용이 생긴다.                                                     |
| 6   | 사라진 grant의 표시      | grant가 남아 있는지 확인하고 표시하는 일을 하나의 Lua script로 묶는다. 없으면 `false`다. 단순 `HSETNX`는 만료된 key를 TTL 없이 다시 만든다. [Session 저장소](../../src/CloudSharp.Infrastructure/Auth/Sessions/SessionStoreLuaScripts.cs)도 여러 단계를 script로 묶는다.                        | 표시를 남긴 뒤 TTL을 다시 건다. 두 명령 사이에 멈추면 만료되지 않는 key가 남는다.                                                    |
| 7 | SH-13의 감사 | RP-92 구현이 실제로 폐기한 링크마다 같은 트랜잭션에 감사도 등록한다. 반환형은 `Result`로 유지한다. | RP-92가 폐기한 링크 목록을 반환하고 TR-06이 별도 감사 포트를 호출한다. |
| 8 | grant 저장 포트 | 사용자와 공유 grant에 공통 `IDownloadGrantStore`를 사용해 저장 형식과 TTL을 한 곳에서 관리한다. | 공유 전용 저장 포트를 따로 유지한다. |
| 9 | 집계 표시의 입력 | 조회할 때 쓴 `TokenHash`를 표시 메서드에 직접 전달한다. grant마다 key 하나만 관리한다. | GrantId에서 token 해시를 찾는 역조회 key를 같은 TTL로 추가한다. |

## 정할 것

- **요청 제한의 위치.** Core 포트와 API 필터 중 하나를 고른다. 비밀번호 실패를 세려면 유즈케이스의 결과를 알아야 한다. 수치와 IP 신뢰 경계는 [유즈케이스 문서](../use-cases/share-link-use-cases.md#추가로-정할-항목)에 남아 있다.

## 쓰기 단계에서 보류한 항목

### 조회 연동 검증 완료

쓰기 구현(`dec19b7`) 당시에는 조회 포트가 없어 쓰기만 검증하는 테스트를 추가했다. 조회 포트 구현(`6076e2d`) 후 `e55ab9f`에서 [통합 테스트 명세](../tests/infrastructure/share-link-repository-integration-test-cases.yaml)의 아래 세 케이스를 PostgreSQL로 다시 실행했다. 입력 변형을 포함해 6건 모두 통과했다.

| 케이스 | 필요했던 조회 | 확인한 결과 |
|---|---|---|
| RP-85-DB-01 | RP-82 | 조회한 링크의 정책 변경·재활성화·직접 폐기·만료 각각에서 버전 4와 해당 이벤트 한 건을 저장한다. |
| RP-85-DB-02 | RP-82 | 트랜잭션 없이 변경을 등록하면 `InvalidOperationException`이 발생한다. 이후 저장해도 상태와 버전이 유지되고 Outbox 행이 생기지 않는다. |
| RP-90-DB-02 | RP-82·86·87 | 생성보다 1마이크로초 이른 접근은 기록하지 않고 세 조회가 모두 성공한다. 생성 시각과 같은 접근은 기록한다. |

### RP-93 인덱스 추가 보류

`DeleteEndedAsync`는 구현해 등록했다. [Share Link 포트 벤치마크](../../benchmarks/sql/README.md#share-link-포트)에서 하루치 정리는 기존 쿼리가 약 30ms·6,825버퍼, `revoked-at-index` 변형이 1.2ms·1,064버퍼였다. 주기적으로 실행하는 정리를 위해 링크를 폐기할 때마다 인덱스를 갱신하는 비용을 추가하지 않기로 했다. 정리 작업이 실행 주기 안에 끝나지 않거나 미처리 링크가 누적되면 운영 규모에 맞춰 두 변형의 정리 시간과 폐기 비용을 다시 비교한다.

## 남은 연동 작업

P2-06에서 SH-10·11의 공통 `IDownloadGrantStore` 전환, `TokenHash` 전달, 저장소 객체 확인과 Redis 통합 테스트 7건을 진행한다. SH-12·14는 Worker handler와 유즈케이스 등록이, SH-01~10은 endpoint가 더 필요하다.

## 검증 기준

PostgreSQL과 Redis 통합 테스트로 다음을 확인한다. [통합 테스트 명세](../tests/infrastructure/share-link-repository-integration-test-cases.yaml) RP-84·85·92의 이벤트 수집, 버전 충돌과 롤백은 [Outbox 명세](../tests/infrastructure/outbox-integration-test-cases.yaml)의 OB-SH-01~03이, RP-94에서 RP-81로 이어지는 삭제 순서와 롤백은 [Trash 명세](../tests/infrastructure/trash-repository-integration-test-cases.yaml)의 RP-81-DB-04·07이 다룬다.

- **관리 조회.** 다른 Mount의 링크는 `null`이다. 네 상태의 링크와 휴지통·`PURGED` 대상을 읽고, 표시명이 없는 생성자는 `null`로 담는다. 조회한 링크를 바꿔 RP-85로 저장할 수 있다.
- **목록.** 만료 시각만 지난 `ACTIVE`·`DISABLED` 링크는 `EXPIRED` 조건에만 나오고, 만료 시각과 `Now`가 같으면 `EXPIRED`다. 다른 Mount의 대상 PublicId는 빈 페이지다. `created_at`이 같은 링크를 지나는 페이지에서 두 방향 모두 누락과 중복이 없다. 형식이 틀린 cursor와 정렬 시각이 없는 cursor는 `CURSOR_INVALID`다.
- **공개 접근.** token 해시와 내부 ID 조회가 같은 snapshot을 반환한다. 끝난 링크, `DELETING` Space, 휴지통의 대상과 조상을 거르지 않는다. 최상위 대상의 `Ancestors`는 비어 있고 폴더 링크의 `Ancestors`에 공유 root가 없다. 파일 링크만 `File`을 담는다. 순환하는 사슬은 예외다.
- **집계.** 한도 1에서 동시에 완료를 올려도 하나만 `true`이고 수는 1이다. 시도보다 많은 완료는 `false`다. 버전과 `updated_at`은 그대로이며, 관리자의 정책 변경이 집계 값을 덮어쓰지 않는다.
- **접근 시각.** 첫 접근과 정확히 5분 뒤의 접근은 기록하고 그 전의 접근은 기록하지 않는다. 생성 시각보다 이른 접근 뒤에도 링크를 읽을 수 있다.
- **만료 대상.** 만료 시각과 기준 시각이 같은 링크를 포함하고, 끝난 링크와 만료 시각이 없는 링크는 빠진다. 순서와 batch 크기를 지킨다.
- **정리.** 기준 시각과 같은 `REVOKED`·`EXPIRED` 링크는 지우고 그보다 늦은 링크는 남긴다. 저장 상태가 `ACTIVE`·`DISABLED`인 만료 링크는 지우지 않는다. batch 크기를 지키고 지운 수를 반환하며, 롤백하면 모두 돌아온다. 트랜잭션 없이 부르면 `InvalidOperationException`이다.
- **대상 영구 삭제.** RP-92가 실제 폐기한 링크마다 시스템 감사와 폐기 이벤트가 한 건씩 남는다. 반복 호출로 중복되지 않고, 버전 충돌이나 감사 저장 실패로 롤백하면 둘 다 남지 않는다.
- **grant(Redis).** 사용자·공유 grant는 각각 key 하나에 저장되고 token 원문은 저장되지 않는다. 같은 `TokenHash`로 동시에 표시해도 하나만 `true`이며 만료 시각은 유지된다. 만료·제거된 grant에 표시해도 key가 생기지 않는다. Redis 장애는 `DEPENDENCY_UNAVAILABLE`이다.
