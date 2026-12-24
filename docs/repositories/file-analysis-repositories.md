# File Analysis Repository

FileAnalysis 유즈케이스(FA-01~08)가 쓰는 PostgreSQL 포트(RP-95~108), 원문 처리 포트와 다른 문서에서 정한 재사용 포트를 다룬다. [FileAnalysis 유즈케이스](../use-cases/file-analysis-use-cases.md#core-구현-계약) · [file_analyses 테이블](../../.llm/database/content.md#file_analyses) · [FileAnalysis 도메인](../../.llm/domains/file-analysis.md) · [공통 Repository 계약](persistence-repositories.md#공통-계약)

호출 순서와 포트 계약은 [저장소 기본값](#저장소-기본값) 1~8을 반영한 확정 설계다. 유즈케이스 문서의 결정은 “분석 기본값”으로 구분한다. 구현 여부는 현황 열과 [남은 연동 작업](#남은-연동-작업)에서 확인할 수 있다.

| 구분 | 구현 | 구현 없음 |
|---|---|---|
| 이 문서의 PostgreSQL 포트 | RP-95~108 | 없음 |
| 처리 포트 | 없음 | 검사기, 유형 판별, 썸네일, 미리보기 종류, 자동 태그 색상 |
| [재사용 포트](#이-문서-밖의-포트) | 모두 구현. RP-40은 `Default`만 반환 | 없음 |

RP-95~108과 호출부, API·Worker의 DI를 연결했다. FA-05~08은 API 호스트에서 만들 수 있지만 부를 endpoint와 권한이 아직 없다. 분석 그룹은 처리 포트가 없어 열리지 않는다.

## 유즈케이스별 포트

| 유즈케이스 | 트랜잭션·잠금 | 포트 호출 순서 | 구현이 없는 포트 |
|---|---|---|---|
| FA-01 계획 | 조회는 트랜잭션 밖, 저장만 쓰기 트랜잭션. 잠금 없음 | RP-42 → RP-39 → RP-98 → 검사 상태가 `PENDING`이고 검사 이력이 없으면 RP-40 → 계획한 유형마다 RP-99 → 스캔이 꺼져 있었으면 RP-37 → 저장 | 없음 |
| FA-02 점유 | RP-95는 트랜잭션 밖, 점유는 쓰기 트랜잭션. 잠금 없음 | RP-95 → `PENDING`이면 RP-39 → RP-100 → 저장. 충돌하면 RP-95를 다시 읽고 끝낸다 | 없음 |
| FA-02 실행 | 트랜잭션 없음 | 이어받은 실행이면 RP-39 → `THUMBNAIL`이면 RP-108로 반영된 `METADATA` 조회 → 유형별 [처리 포트](#처리-포트) | 처리 포트 |
| FA-02 결과 반영 | 쓰기 트랜잭션. `METADATA`·`THUMBNAIL`은 항목과 Space 잠금 | RP-95 → `METADATA`·`THUMBNAIL`이면 RP-39 `FindByIdForUpdateAsync` → RP-100 → [유형별 반영](#유형별-반영) → 저장 | 자동 태그 색상 |
| FA-02 실패 기록 | 쓰기 트랜잭션. 잠금 없음 | RP-95 → RP-100 → 자동 재시도면 RP-99, 마지막으로 실패한 `MALWARE_SCAN`이면 RP-39 → RP-37 → 저장 | 없음 |
| FA-02 자산 정리 | 커밋 뒤, 트랜잭션 없음 | 버린 썸네일이면 `IThumbnailGenerator.DeleteAsync` | 썸네일 |
| FA-03 재전달 | 후보 조회는 트랜잭션 밖, 실행마다 쓰기 트랜잭션과 실행 행 잠금 | RP-101 → 실행마다 RP-66 → RP-64 → `IEventCollector` → 저장 | 없음 |
| FA-03 시간 초과 | 위와 같음 | 유형마다 RP-102 → 실행마다 RP-66 → RP-64 → RP-100 → 저장 → 자동 재시도면 RP-99, 마지막으로 실패한 `MALWARE_SCAN`이면 RP-39 → RP-37 → 저장 | 없음 |
| FA-03 재계획 | 후보 조회는 트랜잭션 밖, 파일마다 쓰기 트랜잭션과 파일 잠금 | RP-103 → 파일마다 RP-67 → RP-64 → FA-01의 조회와 저장 | 없음 |
| FA-04 스캔 중지 | 후보 조회는 트랜잭션 밖, batch마다 쓰기 트랜잭션. 잠금 없음 | RP-44 → 실행마다 RP-96 → RP-100 → 파일의 검사 상태가 `PENDING`이고 `PURGED`가 아니면 RP-37 → 저장 | 없음 |
| FA-05 실패 조회 | 없음 | RP-104 | 없음 |
| FA-06 재시도 | 한 쓰기 트랜잭션. Mount 공유 잠금, 파일 항목과 Space 잠금 | RP-29 공유 → RP-95(Mount 범위) → RP-39 `FindByIdForUpdateAsync` → RP-97 → `MALWARE_SCAN`일 때만 (RP-40 → RP-37) → RP-99 → RP-106 → 저장 | 없음 |
| FA-07 실패 조회 (관리자) | 없음 | RP-105 | 없음 |
| FA-08 재시도 (관리자) | 한 쓰기 트랜잭션. 파일 항목과 Space 잠금 | RP-95(범위 없음) → RP-39 `FindByIdForUpdateAsync` → 이후는 FA-06과 같음 | 없음 |

RP-39는 따로 적지 않으면 `FindByIdAsync`다. 앞 단계에서 끝나면 뒤의 포트를 부르지 않는다.

- FA-01은 파일이 없거나 `PURGING`·`PURGED`이거나 Space가 `DELETING`·`DELETED`이면 RP-98 전에 빈 결과로 끝난다. 새로 저장할 것이 없으면 트랜잭션을 열지 않는다.
- FA-02는 실행이 없거나, 이미 끝났거나, 다른 Job이 처리 중이면 첫 RP-95만 읽고 끝난다. 메시지의 분석 유형이 저장된 유형과 다르면 `JOB_SCHEMA_UNSUPPORTED`다. 대상이 사라졌으면 처리 포트를 부르지 않고 RP-100으로 실행을 `ANALYSIS_TARGET_UNAVAILABLE`로 끝낸다.
- FA-02의 결과 반영이 `PRECONDITION_FAILED`나 [태그 유일성 충돌](tag-repositories.md#저장)로 실패하면 RP-95를 다시 읽고 반영 트랜잭션만 되풀이한다(분석 기본값 14). 처리 포트는 다시 부르지 않는다.
- FA-03은 RP-64로 판정한 전달 상태가 `None`·`Succeeded`일 때만 이후 포트를 부른다. `Suspected`면 경보만 보낸다.
- FA-04는 끈 시각이 현재보다 늦으면 RP-44를 부르지 않는다. batch가 `PRECONDITION_FAILED`면 롤백하고 RP-44부터 다시 읽는다.
- FA-06·08은 `MALWARE_SCAN`의 파일 버전이 충돌했을 때만 새 트랜잭션에서 잠금과 조회부터 한 번 더 처리한다. 두 번째도 충돌하면 `REQUEST_CONFLICT`다. [계획과 재시도의 트랜잭션](#계획과-재시도의-트랜잭션)

### 유형별 반영

| 유형 | 포트 호출 순서 |
|---|---|
| `MALWARE_SCAN` (FL-04) | RP-39 → 파일에 판정을 반영하면 RP-37 → `PENDING`에서 `MALICIOUS`로 바뀌면 RP-107 |
| `METADATA` | RP-68 → 포인터를 옮겼고 파일의 첫 결과면 자동 태그(TG-08) → 미리보기 종류가 `IMAGE`·`VIDEO`면 RP-97로 `THUMBNAIL` 이력 확인 → 이력이 없으면 RP-99 |
| `THUMBNAIL` | RP-68 |

자동 태그는 RP-57·53·54·55·37을 [Tag Repository의 TG-08 순서](tag-repositories.md#유즈케이스별-포트)로 부르고, Tag를 새로 만들 때만 색상 정책을 쓴다. 대상이 사라진 `METADATA`는 RP-68을 부르지 않고 결과만 기록한다(분석 기본값 17). 대상이 사라진 `THUMBNAIL`은 실행을 `ANALYSIS_TARGET_UNAVAILABLE`로 끝내고 커밋 뒤 자산을 지운다.

## 저장소 계약

[FileAnalyses 포트 폴더](../../src/CloudSharp.Core/Abstractions/Persistence/FileAnalyses)의 포트에 RP-95~108을 배정한다. 같은 폴더의 RP-57·66·67·68은 [다른 문서](#이-문서-밖의-포트)가 계약을 정한다.

| ID | 작업·Core 포트 | 주요 호출 경로·입력 | 결과와 계약 | 현황 |
|---|---|---|---|---|
| RP-95 | 실행 조회 · [IFileAnalysisReader](../../src/CloudSharp.Core/Abstractions/Persistence/FileAnalyses/IFileAnalysisReader.cs) `ReadAsync` | FA-02·08(실행 PublicId), FA-06(Mount 내부 ID, 실행 PublicId) | 실행과 Space·Mount PublicId를 `FileAnalysisReadSnapshot`으로 읽는다. 없거나 지정 Mount 밖이면 `null`이다. 상태로 거르지 않는다. | 구현 · 등록 |
| RP-96 | 내부 ID 실행 조회 · 같은 포트 `FindByIdAsync` | FA-04 · RP-44가 돌려준 실행 내부 ID | `FileAnalysis`를 읽는다. 없으면 `null`이다. | 구현 · 등록 |
| RP-97 | 최신 실행 조회 · 같은 포트 `FindLatestAsync` | FA-02(`THUMBNAIL` 이력), FA-06·08(최신 여부) · 파일 내부 ID, 유형 | 상태·schema version과 관계없이 순서가 가장 큰 실행을 읽는다. 이력이 없으면 `null`이다. | 구현 · 등록 |
| RP-98 | 계획된 유형 조회 · 같은 포트 `ReadExistingTypesAsync` | FA-01·03 · 파일 내부 ID | 실행이 하나라도 있는 유형의 집합을 반환한다. 없으면 빈 집합이다. | 구현 · 등록 |
| RP-99 | 새 실행 등록 · [IFileAnalysisWriter](../../src/CloudSharp.Core/Abstractions/Persistence/FileAnalyses/IFileAnalysisWriter.cs) `AddAsync` | FA-01~03·06·08 · 활성 트랜잭션, 새 `FileAnalysis` | 행을 등록하고 `FileAnalysisPlanned`를 수집한다. 같은 순서가 이미 있으면 저장할 때 `ANALYSIS_INVALID_STATE`다. | 구현 · 등록 |
| RP-100 | 실행 변경 등록 · 같은 포트 `UpdateAsync` | FA-02~04 · 활성 트랜잭션, 변경한 `FileAnalysis`, 관찰한 상태와 JobId | 관찰한 두 값을 동시성 원본 값으로 두고 변경을 등록하며, 실행이 남긴 이벤트를 수집한다. 그 사이 바뀌었으면 저장할 때 `PRECONDITION_FAILED`다. | 구현 · 등록 |
| RP-101 | 재전달 후보 조회 · [IFileAnalysisMaintenanceReader](../../src/CloudSharp.Core/Abstractions/Persistence/FileAnalyses/IFileAnalysisMaintenanceReader.cs) `ReadPendingForRedeliveryAsync` | FA-03 · 첫 실행과 재시도의 생성 기준 시각, batch 크기, 이전 페이지의 마지막 PublicId | 기준보다 먼저 만든 `PENDING` 실행을 읽는다. 시도 수가 0이면 첫 기준, 1 이상이면 재시도 기준을 쓴다. | 구현 · 등록 |
| RP-102 | 시간 초과 후보 조회 · 같은 포트 `ReadTimedOutAsync` | FA-03 · 유형, 시작 기준 시각, batch 크기, 이전 PublicId | 지정 유형의 `PROCESSING` 실행 중 기준보다 먼저 시작한 실행을 읽는다. | 구현 · 등록 |
| RP-103 | 미계획 파일 조회 · 같은 포트 `ReadUnplannedFilePublicIdsAsync` | FA-03 · 생성 시각의 하한(포함)과 상한(제외), batch 크기, 이전 PublicId | `METADATA` 실행이 없는 파일의 PublicId를 읽는다. `PURGING`·`PURGED` 파일과 `DELETING`·`DELETED` Space의 파일은 뺀다. | 구현 · 등록 |
| RP-104 | Mount 실패 목록 조회 · [IFailedFileAnalysisReader](../../src/CloudSharp.Core/Abstractions/Persistence/FileAnalyses/IFailedFileAnalysisReader.cs) `ReadMountPageAsync` | FA-05 · Mount 내부 ID, 유형(선택), cursor, 한도 1~100 | [실패 목록](#실패-목록-rp-104105) 조건에 맞는 실행을 한 페이지 읽는다. 잘못된 cursor는 `CURSOR_INVALID`다. | 구현 · 등록 |
| RP-105 | 관리자 실패 목록 조회 · 같은 포트 `ReadAdminPageAsync` | FA-07 · 유형(선택), cursor, 한도 1~100 | RP-104와 같은 조건을 Space 구분 없이 적용한다. 항목에 Space·Mount PublicId와 실행기 이름·버전을 더한다. | 구현 · 등록 |
| RP-106 | 재시도 감사 등록 · [IFileAnalysisAuditWriter](../../src/CloudSharp.Core/Abstractions/Persistence/FileAnalyses/IFileAnalysisAuditWriter.cs) `RecordRetryAsync` | FA-06·08 · 활성 트랜잭션, `FileAnalysisRetryAudit` | [수동 재시도 감사](#재시도-감사-rp-106) 한 건을 등록한다. | 구현 · 등록 |
| RP-107 | 악성 탐지 감사 등록 · 같은 포트 `RecordMalwareDetectionAsync` | FA-02(FL-04) · 활성 트랜잭션, 판정을 반영한 실행과 파일의 식별자·소속, 판정 시각 | [시스템 감사](#악성-탐지-감사-rp-107) 한 건을 등록한다. | 구현 · 등록 |
| RP-108 | 반영된 메타데이터 조회 · `IFileAnalysisReader` `ReadAppliedMetadataAsync` | FA-02(`THUMBNAIL`) · 파일 내부 ID | [반영된 결과](#반영된-메타데이터-rp-108)를 `FileMetadataReadSnapshot?`으로 읽는다. | 구현 · 등록 |

[FileAnalysisReader](../../src/CloudSharp.Infrastructure/Persistence/Repositories/FileAnalyses/FileAnalysisReader.cs)가 RP-95~98·101~103·108을, [FileAnalysisWriter](../../src/CloudSharp.Infrastructure/Persistence/Repositories/FileAnalyses/FileAnalysisWriter.cs)가 RP-99·100을, [FailedFileAnalysisReader](../../src/CloudSharp.Infrastructure/Persistence/Repositories/FileAnalyses/FailedFileAnalysisReader.cs)가 RP-104·105를, [FileAnalysisAuditWriter](../../src/CloudSharp.Infrastructure/Persistence/Repositories/FileAnalyses/FileAnalysisAuditWriter.cs)가 RP-106·107을 구현하며 [AddPostgreSqlPersistence](../../src/CloudSharp.Infrastructure/Persistence/DbContext/PersistenceServiceCollectionExtensions.cs)에 scoped로 등록했다.

## 실행 조회와 변경 등록 (RP-95~100)

- **소속 식별자.** 테이블에 Space ID가 없으므로 조회할 때 Mount의 Space를 함께 읽는다(분석 기본값 13). 종료 이벤트에 쓸 Space·Mount·파일 PublicId도 같은 조회에서 채운다. RP-101·102도 같다.
- **상태로 거르지 않는다.** RP-95~98은 끝난 실행, `PURGED` 파일, `DELETED` Space의 실행도 반환한다. 점유, 최신 여부, 404와 409의 판정은 Core가 맡는다.
- **최신 실행.** RP-97은 실행 순서만 비교한다. 재시도를 기다리는 `PENDING` 실행이 최신이면 그 실행을 반환하며, 이때 결과는 `null`이다. `files.latest_*_analysis_id`가 가리키는 반영된 결과와 다를 수 있다. [공통 규칙](../use-cases/file-analysis-use-cases.md#공통-규칙)
- **변경 등록.** RP-99·100은 활성 트랜잭션이 없으면 `InvalidOperationException`을 던진다. RP-100이 바꾸는 열은 상태, JobId, 결과, 오류 코드, 시도 수, 시작·종료 시각이다. 파일, 유형, 순서, schema version과 실행기 정보는 바꾸지 않는다.
- **순서 경합.** `ux_file_analyses_execution`의 유일 키는 `(file_id, analysis_type, execution_sequence)`다. schema version이 달라도 같은 순서를 두 번 쓸 수 없다. UnitOfWork가 위반을 `ANALYSIS_INVALID_STATE`로 바꾼다. FA-01의 처리기는 이 오류를 받으면 한 번 더 계획하고, FA-06·08은 409로 끝낸다. [테이블 제약](../../.llm/database/content.md#file_analyses)

## 계획과 재시도의 트랜잭션

저장소 기본값 7은 계획과 수동 재시도를 구분한다.

- **FA-01.** RP-42·39·98과 필요한 RP-40을 잠금 없이 읽는다. 새 실행이나 `SKIPPED` 전이가 있을 때만 쓰기 트랜잭션을 연다. 조회 뒤 삭제가 시작돼도 파일 행이 남아 있으면 새 실행이 생길 수 있다. 이 경합은 허용하며 FA-02가 시작 시 다시 확인해 실행기를 부르지 않고 `ANALYSIS_TARGET_UNAVAILABLE`로 끝낸다. FA-03의 재계획은 RP-67로 잠근 트랜잭션 안에서 조회와 저장을 모두 한다.
- **FA-06.** 인가된 Mount를 RP-29 `Shared`로 먼저 잠근다. Mount가 없거나 인가된 Space와 소속이 다르면 404다. RP-95로 해당 Mount의 실행을 찾고 RP-39로 파일 항목과 Space를 잠근 뒤 최신 상태를 읽는다. 파일·실행의 소속이 다르거나 대상이 없으면 404다. 파일이 `PURGING`·`PURGED`이거나 Space가 `DELETING`·`DELETED`여도 404다. Space와 Mount 모두 `ACTIVE`여야 하며 보관 상태면 각각 409 `SPACE_ARCHIVED`·`MOUNT_ARCHIVED`다.
- **FA-08.** RP-95로 전체 범위에서 실행을 찾고 RP-39로 파일 항목과 Space를 잠가 다시 확인한다. 대상 없음과 파일의 영구 삭제 상태는 404, Space의 삭제 상태는 409 `ANALYSIS_INVALID_STATE`다. 보관된 Space·Mount도 허용하므로 RP-29는 생략한다.
- **두 재시도 공통.** 잠금 뒤 RP-97로 최신 여부를 확인한다. [재시도 조건](../use-cases/file-analysis-use-cases.md#실패-조회와-재시도-fa-0508)을 통과하면 필요한 파일 변경과 새 실행, Outbox, 감사를 한 트랜잭션에서 저장한다. 커밋 또는 롤백까지 잠금을 유지한다. 상태 확인에 실패하면 아무것도 등록하지 않는다. 대상 실행은 파일 잠금을 얻기 전에 읽으므로, 상태와 오류 코드는 잠근 뒤 RP-97로 읽은 최신 실행으로 판단한다. [FileAnalysisManualRetryWorkflow](../../src/CloudSharp.Core/UseCases/FileAnalyses/FileAnalysisManualRetryWorkflow.cs)

## 복구 후보 조회 (RP-101~103)

- **후보만 고른다.** 세 조회는 행을 잠그지 않는다. FA-03이 후보마다 RP-66·67로 잠근 뒤 조건을 다시 확인한다.
- **순서와 페이지.** PublicId 오름차순으로 읽고, 다음 페이지는 이전 PublicId보다 큰 행부터 읽는다. 격리됐거나 전달 중인 후보가 첫 페이지를 채워도 그 뒤를 확인하기 위해서다. FA-03은 복구한 수가 batch 크기에 이르거나 페이지가 덜 찰 때까지 이어서 읽는다.
- **경계.** 생성·시작 시각이 기준과 같은 실행은 후보가 아니다. RP-103만 하한을 포함한다.
- **비용은 재지 않았다.** FA-03은 기본 1분마다 이 조회를 부른다. `directory_entries`에는 생성 시각으로 시작하는 인덱스가 없어 RP-103이 파일 수에 비례해 읽을 수 있다. [SQL 벤치마크](../../benchmarks/sql/README.md#file-analysis-포트)의 `file-analysis-ports`도 RP-104·105와 실행을 끝내는 갱신만 잰다.

## 실패 목록 (RP-104·105)

FA-05·07의 [유즈케이스](../use-cases/file-analysis-use-cases.md#실패-조회와-재시도-fa-0508)와 저장소 기본값 1~3을 따른다.

- **대상.** 파일·유형마다 최신 실행을 정한 뒤, 그 실행이 `FAILED`·`PARTIAL`인 것만 담는다. 재시도가 만든 `PENDING` 실행이 있으면 이전 실패는 나오지 않는다.
- **제외.** 오류 코드가 `ANALYSIS_SCAN_DISABLED`·`ANALYSIS_TARGET_UNAVAILABLE`인 실행, `PURGING`·`PURGED` 파일, `DELETING`·`DELETED` Space의 실행은 뺀다. 휴지통 파일과 보관된 Space·Mount의 실행은 포함한다. 제외는 페이지를 자르기 전에 적용한다.
- **정렬과 cursor.** `completed_at DESC, public_id DESC`다. 공용 [KeysetCursor](../../src/CloudSharp.Infrastructure/Persistence/Repositories/KeysetCursor.cs)에 마지막으로 반환한 실행의 완료 시각과 PublicId를 담는다. 잘못된 형식이나 정렬 시각 누락은 `CURSOR_INVALID`다. 다음 페이지는 완료 시각이 더 이르거나 같은 시각에 PublicId가 더 작은 실행부터 읽는다. [API PageCursor](../../src/CloudSharp.Api/Contracts/Paging/PageCursor.cs)가 요청자·경로·`analysisType` 등 조회 조건에 묶어 서명한다.
- **페이지.** `limit + 1`건을 읽어 다음 행이 있을 때만 `NextCursor`를 만든다.
- **노출.** RP-104 항목에는 실행기 이름·버전이 없다(분석 기본값 15). RP-105 항목에만 담는다.
- **최신 판정.** `FAILED`·`PARTIAL`인 후보마다 같은 `file_id`·`analysis_type`에 더 큰 `execution_sequence`가 있는지 `NOT EXISTS`로 확인한다. 내부 조회에 상태·오류 코드·schema version·cursor 조건을 적용하면 새 실행이 있어도 이전 실패가 다시 나타날 수 있다. 모든 제외 조건과 최신 판정을 마친 뒤 `limit + 1`을 적용한다.
- **cursor 조건.** `(completed_at, public_id) < (x, y)`를 행 값으로 비교한다. 인덱스 범위 조건이 되어 cursor 앞의 행을 읽지 않는다. [RP-48과 같은 방식](tag-repositories.md#저장소-기본값)
- **인덱스.** `idx_file_analyses_failed_admin`을 둔다. `(completed_at DESC, public_id DESC)`에 `status IN ('FAILED', 'PARTIAL')` 조건을 붙인 부분 인덱스다. 후보였던 Mount용 `(mount_id, completed_at DESC, public_id DESC)`는 두지 않는다. [측정 결과](../../benchmarks/sql/README.md#file-analysis-포트)
  - RP-105 첫 페이지는 기본 구성에서 101 ms·21,329버퍼에서 2.6 ms·6,096버퍼로 줄었다. 실패율 0.1~10%와 이력 5~15회에서 모두 30~90배 빨라졌다.
  - 쓰기는 `FAILED`·`PARTIAL`로 끝나는 실행마다 약 3버퍼(6%) 늘고 `COMPLETED`는 그대로다.
  - 관리자용이 있으면 큰 Mount의 RP-104도 16.2 → 2.3 ms가 된다. Mount용을 더해도 플래너가 대부분 관리자용을 골라 추가 쓰기 비용만 남는다.
  - 가려진 실패가 대부분인 Mount는 인덱스와 관계없이 이력에 비례한다. 파일 2만 개를 5번씩 재시도한 Mount가 약 0.3초다.

## 감사 등록 공통 규칙

RP-106·107은 같은 `IFileAnalysisAuditWriter`에 둔다. 활성 트랜잭션이 없으면 `InvalidOperationException`을 던진다. 호출자가 넘긴 값으로 `audit_events` 한 건만 등록하고 추가 SELECT나 저장은 하지 않는다. 등록 또는 저장에 실패하면 해당 업무 변경과 Outbox를 함께 롤백하고 [운영 경보](#감사-실패-경보)를 보낸다. [감사 설계](../../.llm/database/integration-operations.md#audit_events) · [휴지통 감사](trash-repositories.md#요청과-재시작-감사)

| 공통 열 | 값 |
|---|---|
| `event_id`, `source_event_id` | 새 UUIDv7, `null`. 업무 트랜잭션에서 직접 기록한다 |
| `subject_type`, `subject_public_id` | `FILE`, 파일 PublicId. 파일과 분석 이력이 삭제된 뒤에도 파일별로 찾을 수 있다 |
| `space_id`, `space_public_id` | 해당 Space의 내부 ID와 PublicId |
| `outcome`, `reason_code` | `SUCCESS`, `null`. 관리자가 입력한 사유는 RP-106의 metadata에만 담는다 |
| `created_at` | 감사 행을 작성한 UTC 시각. 업무 발생 시각은 아래의 `occurred_at`에 둔다 |

### 감사 실패 경보

[FileAnalysisAuditedTransaction](../../src/CloudSharp.Core/UseCases/FileAnalyses/FileAnalysisAuditedTransaction.cs)이 FA-02의 반영과 FA-06·08의 트랜잭션을 감싼다. 트랜잭션 시작 전과 콜백 진입 때마다 이전 감사 등록 정보를 지운다. 경보는 트랜잭션 실행기가 종료된 뒤 마지막 시도에 대해서만 보낸다.

- **커밋 전 실패**는 감사 등록·저장 중 오류나 예외로 업무 변경까지 롤백된 경우다. `Failed`로 알리고 `file_analysis.audit.failures`를 올린다.
- **커밋 결과 불명**은 업무 콜백이 성공한 뒤 트랜잭션 실행기가 오류를 반환하거나 예외를 던진 경우다. 커밋 응답만 유실됐을 수 있으므로 `CommitUnconfirmed`로 알리고 `file_analysis.audit.commit_unconfirmed`를 올린다. 같은 `DEPENDENCY_UNAVAILABLE`도 발생 단계에 따라 구분한다. 호출자에게 원래 오류나 예외를 전달한다.
- **경보 제외** 대상은 파일 버전 충돌(`PRECONDITION_FAILED`), 실행 순서 충돌(`ANALYSIS_INVALID_STATE`), 취소와 감사 등록 전 실패다. 경합 뒤 다음 트랜잭션을 열지 못해도 이전 감사로 경보하지 않는다.
- [FileAnalysisAuditAlerts](../../src/CloudSharp.Infrastructure/Observability/FileAnalysisAuditAlerts.cs)는 Meter `CloudSharp.Audit`에서 각 경우를 매번 세고, 같은 파일·감사 종류·경보 유형의 Error 로그는 5분에 한 번 남긴다. 로그에는 감사 종류, 파일·분석 PublicId와 오류 코드(없으면 형식 이름)만 담는다.

### 재시도 감사 (RP-106)

FA-06·08은 새 실행을 등록한 뒤 `RecordRetryAsync`를 한 번 부른다. 자동 재시도는 제외한다. `FileAnalysisRetryAudit`에 `FilePublicId`, `MountPublicId`, `AnalysisType`, `OccurredAt`을 더한다. 파일·Mount PublicId와 유형은 각각 재시도할 파일, RP-95의 결과, 이전 실행에서 가져온다. Space는 FA-06이 인가 컨텍스트에서, FA-08이 RP-95의 결과에서 넘긴다(저장소 기본값 4·5).

| 열 | 값 |
|---|---|
| `event_type` | `FILE_ANALYSIS_RETRY_REQUESTED` |
| `actor_type`, `actor_user_id`, `actor_public_id` | `USER`와 Session 행위자의 두 ID. Session이 아닌 행위자는 `ArgumentException`이다 |
| `metadata_json` | `mountPublicId`, `previousAnalysisPublicId`, `newAnalysisPublicId`, `analysisType`. FA-08만 필수 `reason`을 추가한다 |
| `occurred_at` | 새 실행의 `CreatedAt`을 그대로 전달한 `OccurredAt` |

### 악성 탐지 감사 (RP-107)

FL-04가 파일 검사 상태를 `PENDING`에서 `MALICIOUS`로 바꾸고 RP-37에 등록했을 때만 `RecordMalwareDetectionAsync`를 한 번 부른다(저장소 기본값 6). `COMPLETED`와 `PARTIAL`의 악성 판정 모두 해당한다. 파일을 바꾸지 않은 결과, 취소된 실행의 늦은 결과, 이미 끝난 실행의 재전달에는 기록하지 않는다. 반영 충돌로 롤백하면 같은 검사 결과로 반영만 다시 시도하며, 최종 커밋에 한 건만 남긴다.

| 열 | 값 |
|---|---|
| `event_type` | `FILE_MALWARE_DETECTED` |
| `actor_type`, `actor_user_id`, `actor_public_id` | `SYSTEM`, `null`, `null` |
| `metadata_json` | `mountPublicId`, `analysisPublicId`만 허용한다 |
| `occurred_at` | `MarkScanMalicious`에 넘긴 판정 시각 |

FA-02가 RP-95로 읽은 실행에서 Space·Mount와 실행의 식별자를, FL-04가 RP-39로 읽은 파일에서 대상 PublicId를 가져온다. 분석 완료, 파일 변경, Outbox, 탐지 감사는 함께 커밋한다.

## 반영된 메타데이터 (RP-108)

FA-02가 썸네일을 만들 때 `IFileAnalysisReader.ReadAppliedMetadataAsync`로 `files.latest_metadata_analysis_id`가 가리키는 같은 파일의 `METADATA` 결과를 읽는다(저장소 기본값 8). `COMPLETED`·`PARTIAL` 결과의 `previewKind`를 기존 [FileMetadataReadSnapshot](../../src/CloudSharp.Core/Abstractions/Persistence/Files/IFileAnnotationReader.cs)에 담는다. 파일이나 포인터가 없으면 성공 값 `null`, 결과에 종류가 없으면 `PreviewKind = null`인 snapshot이다.

- 더 최근 실행이 `PENDING`·`PROCESSING`·`FAILED`여도 반영된 결과를 쓴다. RP-97은 최신 여부와 이력 확인에만 쓴다.
- `IMAGE`·`VIDEO`일 때만 생성기를 부른다. 대상 확인을 통과했지만 반영된 종류가 없거나 지원하지 않으면 `ANALYSIS_UNSUPPORTED`로 끝낸다. 조회 장애는 그대로 전파한다.
- 포인터 조회와 매핑은 [AppliedMetadataProjection](../../src/CloudSharp.Infrastructure/Persistence/Repositories/FileAnalyses/AppliedMetadataProjection.cs)에 있다. 파일 조회식을 받으므로 RP-38의 분석 projection을 구현할 때 파일 ID 집합으로 좁혀 한 문장으로 읽는다. RP-108은 태그를 조회하지 않고 RP-38은 파일마다 RP-108을 반복 호출하지 않는다.

## 처리 포트

[Processing 포트 폴더](../../src/CloudSharp.Core/Abstractions/Processing)에 있으며 모두 FA-02가 쓴다. 저장소가 아니므로 RP 번호를 붙이지 않는다. 다섯 포트 모두 운영 구현이 없다.

| 포트 | 입력 | 성공 결과 | 구현 단계 |
|---|---|---|---|
| [IMalwareScanner](../../src/CloudSharp.Core/Abstractions/Processing/IMalwareScanner.cs) `ScanAsync` | 원문 storage 참조, 시간 상한 | 판정(`Passed`·`Malicious`)과 탐지 이름. 끝까지 검사하지 못했으면 경고 `ANALYSIS_SCAN_INCOMPLETE` | P3-04 |
| [IMetadataExtractor](../../src/CloudSharp.Core/Abstractions/Processing/IMetadataExtractor.cs) `ExtractAsync` | 위와 같음 | Magika 그룹(필수), 세부 유형, MIME, 점수 | P3-02·09 |
| [IThumbnailGenerator](../../src/CloudSharp.Core/Abstractions/Processing/IThumbnailGenerator.cs) `GenerateAsync` | 위 두 값, 파일·실행 PublicId, 미리보기 종류(`IMAGE`·`VIDEO`) | 자산 key(필수), 형식, 너비·높이, 크기. 같은 실행은 같은 key를 덮어쓴다 | P3-03 |
| 같은 포트 `DeleteAsync` | 자산 key | 한 건을 지운다. 이미 없으면 성공이다. FA-02는 결과를 확인하지 않는다 | P3-03 |
| [IFileAnalysisPreviewKindSelector](../../src/CloudSharp.Core/Abstractions/Processing/IFileAnalysisPreviewKindSelector.cs) `Select` | 유형 판별 결과 | 미리보기 종류. 지원하지 않으면 `null` | 미리보기 설계 |
| [IFileAnalysisAutoTagColorSelector](../../src/CloudSharp.Core/Abstractions/Processing/IFileAnalysisAutoTagColorSelector.cs) `Select` | Magika 그룹 | 그룹마다 고정된 `#RRGGBB` | P3-09 |

앞의 세 포트를 구현하는 어댑터는 다음을 지켜야 한다. FA-02의 코드가 이 동작을 전제로 한다.

- **시간 상한은 어댑터가 지킨다.** FA-02는 상한을 넘기기만 하고 직접 중단하지 않는다. 상한을 넘으면 `ANALYSIS_TIMEOUT` 실패를 반환한다.
- **실패는 오류 코드를 담은 결과로 반환한다.** 코드가 없으면 `ANALYSIS_PROVIDER_FAILED`로 기록된다. 예외를 던지면 실행을 `FAILED`로 기록하지 못한 채 Job이 격리되고, 격리된 실행은 FA-03도 건너뛴다.
- **연결 장애는 `ANALYSIS_PROVIDER_FAILED`로 바꾼다.** 자동 재시도는 이 코드와 `ANALYSIS_TIMEOUT`에만 적용된다. `DEPENDENCY_UNAVAILABLE`을 그대로 반환하면 재시도 없이 마지막 실패가 된다. 손상됐거나 지원하지 않는 내용은 `ANALYSIS_UNSUPPORTED`, 없는 원문은 `FILE_STORAGE_MISSING`이다. [실패와 재시도](../use-cases/file-analysis-use-cases.md#실패와-재시도)
- **경고 코드가 있으면 부분 성공이다.** 비어 있지 않은 100자 이하여야 한다. 어기거나 필수 값이 비면 실행이 `ANALYSIS_SCHEMA_INVALID`로 끝난다.

[분석 세 그룹과 FA-03의 활성화 조건](../adr/consumer-group-execution.md#활성화-조건)은 처리 포트 다섯 개와 RP-107을 구현한 `IFileAnalysisAuditWriter`의 등록이다. [WorkerHost](../../src/CloudSharp.Api/Hosting/WorkerHost.cs)가 여섯 포트를 함께 확인한다. 감사 포트는 `AddPostgreSqlPersistence`가 등록하므로 남은 조건은 처리 포트다.

## 이 문서 밖의 포트

FileAnalysis 유즈케이스가 쓰지만 다른 문서가 계약을 정하는 포트다.

| 포트 | 쓰는 유즈케이스 | 계약을 정하는 곳 | 현황 |
|---|---|---|---|
| RP-29 `IContentTreeLock` | FA-06(인가된 Mount 공유 잠금) | [Folder Repository](folder-repositories.md#잠금과-트랜잭션) | 구현 |
| RP-37 `IFileWriter` | FA-01~04·06·08(검사 상태), FA-02(자동 태그) | [File Repository](file-repositories.md#저장소-계약) | 구현 |
| RP-39 `IFileAccessReader` | FA-01~03(`FindByIdAsync`), FA-02 반영·FA-06·08(`FindByIdForUpdateAsync`) | [File Repository](file-repositories.md#저장소-계약) | 구현 |
| RP-40 `IMalwareScanPolicyReader` | FA-01·03·06·08 | [File Repository](file-repositories.md#저장소-계약) | `Default` 반환 · 설정 저장소 후속 |
| RP-42 `IAdminFileReader` | FA-01·03(파일 PublicId를 내부 ID로 해석) | [File Repository](file-repositories.md#저장소-계약) | 구현 |
| RP-44 `IScanPendingFileReader` | FA-04 | [File Repository](file-repositories.md#저장소-계약) | 구현 |
| RP-68 `IFileAnalysisResultPointerWriter` | FA-02 반영 | [File Repository](file-repositories.md#저장소-계약) | 구현 |
| RP-53 `ITagWriter`, RP-54 `IFileTagReader`, RP-55 `IFileTagWriter`, RP-57 `IFileAnalysisAutoTagReader` | FA-02(TG-08) | [Tag Repository](tag-repositories.md#저장소-계약) | 구현 |
| RP-64 `IJobDeliveryStatusReader` | FA-03(`JobDeliveryGuard`를 거친다) | [Worker Job Repository](worker-job-repositories.md#업무-복구용-조회) | 구현 |
| `IFileAnalysisMaintenanceReader`의 RP-66 `ReadAnalysisForUpdateAsync`, RP-67 `ReadUnplannedFileForUpdateAsync` | FA-03 | [Worker Job Repository](worker-job-repositories.md#업무-복구용-조회) | 구현 |
| `IJobDeliveryAlerts` | FA-03(`Suspected` 경보) | [Suspected 경보](../adr/consumer-group-execution.md#suspected-경보) | 구현(로그·지표) |
| `IEventCollector` | FA-03 재전달 | [상태 변경 없는 재전달](../adr/outbox-worker.md#상태-변경-없는-재전달) | 구현 |
| `ITransactionExecutor`, `IUnitOfWork` | FA-01~04·06·08 | [트랜잭션 계약](../../src/CloudSharp.Infrastructure/Persistence/Transactions/README.md) | 구현 |
| `IClock` | FA-01~04·06·08 | [공통 시간 정책](../../.llm/common/time.md) | 구현 |
| Mount 인가 서비스(RP-23·12) | FA-05·06의 [Mount 인가 필터](../../src/CloudSharp.Api/Endpoints/Mounts/MountAuthorizationFilter.cs) | [Mount Repository](mount-repositories.md#저장-선행-조건과-트랜잭션) | 구현 · `FILES_REANALYZE` 권한 없음 |

RP-40이 `Default`(스캔 꺼짐)를 반환하는 동안 FA-01은 검사 이력이 없는 `PENDING` 파일을 `SKIPPED`로 바꾸고, FA-06·08의 `MALWARE_SCAN` 재시도는 항상 409 `ANALYSIS_SCAN_DISABLED`다.

## 저장소 기본값

다음 여덟 항목을 확정했고 모두 구현했다.

| # | 항목 | 결정 | 근거 |
|---|---|---|---|
| 1 | 실패 목록 위치 토큰 | `KeysetCursor`에 완료 시각과 실행 PublicId를 담는다. | API가 요청자와 조회 조건에 묶어 서명하므로 저장소에서 필터를 중복 관리할 필요가 없다. |
| 2 | 최신 실행 판정 | 실패·부분 성공 후보에 더 큰 순서의 실행이 없는지 `NOT EXISTS`로 확인한다. | 모든 상태와 schema version을 비교해야 새 실행이 이전 실패를 가린다. |
| 3 | 실패 목록 인덱스 | 기존 구성과 Mount·관리자용 부분 인덱스를 벤치마크로 비교해 관리자용만 도입했다. | RP-105는 모든 분포에서 전체 스캔이 사라졌고, Mount용은 관리자용이 있을 때 이득이 거의 없었다. |
| 4 | 감사 입력과 발생 시각 | 파일·Mount PublicId, 분석 유형, 새 실행 생성 시각을 `FileAnalysisRetryAudit`에 담는다. | 호출자가 이미 가진 값으로 같은 시점을 기록하고 추가 조회를 피한다. |
| 5 | 재시도 감사 대상 | `FILE`을 대상으로 두고 두 실행 PublicId를 metadata에 담는다. | 분석 행을 지운 뒤에도 파일별 감사 이력을 찾을 수 있다. |
| 6 | 악성 탐지 감사 | FL-04가 실제 악성 전이 때 RP-107을 직접 호출한다. 감사 포트를 연결해야 분석 그룹을 연다. | 파일 변경 여부를 아는 단계에서 감사 누락과 중복을 막는다. |
| 7 | 계획과 재시도 조회 | FA-01은 저장만 트랜잭션에 묶는다. FA-06·08은 잠금부터 저장까지 한 트랜잭션에 묶고 FA-06만 Mount도 잠근다. | FA-01은 삭제 경합을 FA-02에서 걸러 낸다. 사용자 재시도에는 활성 Mount가 필요하며 파일 버전과 실행 순서로는 보관을 감지할 수 없다. |
| 8 | 썸네일 미리보기 종류 | RP-108로 반영된 `METADATA` 결과를 읽는다. | 재시도 중이거나 재시도가 실패해도 기존 결과로 썸네일을 만들 수 있다. |

## 남은 연동 작업

저장소 기본값 1~8은 모두 구현했다. 분석과 재시도를 운영에서 쓰려면 다음이 더 필요하다.

- **처리 포트.** [다섯 포트](#처리-포트)의 운영 구현이 없어 분석 세 그룹과 FA-03이 열리지 않는다. 등록하면 [활성화 조건](../adr/consumer-group-execution.md#활성화-조건)이 채워진다.
- **스캔 설정.** RP-40의 설정 저장소와 FA-04를 시작하는 `MalwareScanDisabled` 발행은 [시스템 설정 설계](../decisions/follow-up-use-cases.md#바이러스-스캔-설정)에 따른다. 그 전까지 `MALWARE_SCAN` 재시도는 409 `ANALYSIS_SCAN_DISABLED`다.
- **실행기 설정값.** API와 Worker 호스트는 [같은 등록 코드](../../src/CloudSharp.Api/DependencyInjection/FileAnalysisServiceCollectionExtensions.cs)로 `Workers:FileAnalysis`를 읽는다. 값은 배포 설정에서 오므로 두 프로세스에 같은 설정을 줘야 한다. 다르면 재시도한 실행에 잘못된 실행기 이름·버전이 기록된다.
- **권한과 HTTP.** `FILES_REANALYZE` 권한, 관리자 인가 정책, `ANALYSIS_INVALID_STATE`·`ANALYSIS_SCAN_DISABLED`의 409 등록과 FA-05~08 endpoint가 없다. [선행 변경](../use-cases/file-analysis-use-cases.md#선행-변경)
- **파일 응답.** 반영된 결과를 파일 상세·목록에 보이려면 RP-38의 분석 projection이 필요하다. FA 유즈케이스는 RP-38을 쓰지 않는다.
- **기존 DB.** 배포된 DB가 없어 [EF 모델만 바꿨다](../../ops/migrations/README.md). 이전 모델로 만든 개발 DB에는 네 열 유일 키가 남아 있다. 이어서 쓰려면 `(file_id, analysis_type, execution_sequence)` 중복이 없는지 확인한 뒤 DB를 새로 만들거나 `ux_file_analyses_execution`을 직접 바꾼다.

## 검증 기준

아래는 확정 계약의 검증 기준이다. [Core 명세](../tests/core/file-analysis-test-cases.yaml)는 호출 순서와 업무 결과를, [File 저장소 명세](../tests/infrastructure/file-repository-integration-test-cases.yaml)의 RP-39-DB-07·08은 잠금 범위를 다룬다. [Outbox 명세](../tests/infrastructure/outbox-integration-test-cases.yaml)의 OB-FA-01~03은 이벤트 수집과 실행 순서·상태·JobId 경합을 다룬다. [File Analysis 저장소 명세](../tests/infrastructure/file-analysis-repository-integration-test-cases.yaml)는 RP-95~98·101~108과 FA-06·08의 경합을, [Worker 통합 테스트](../../tests/CloudSharp.Worker.IntegrationTests/PostProcessing/README.md)는 중복 전달과 탐지 감사의 원자성, 재분석 중 썸네일을 다룬다. 처리 포트의 기준만 어댑터 구현과 함께 남아 있다.

- **실행 조회.** 다른 Mount의 실행은 `null`이다. Space ID와 세 PublicId를 채우고, 끝난 실행과 `PURGED` 파일의 실행도 읽는다. schema version이 달라도 순서가 가장 큰 실행이 최신이다. schema version만 다른 같은 파일·유형·순서의 행은 중복으로 거부되고 계획 이벤트도 추가되지 않는다.
- **복구 후보.** 기준 시각과 같은 실행은 빠지고, 시도 수가 0인 실행과 1 이상인 실행에 서로 다른 기준을 적용한다. RP-103은 하한과 같은 파일을 포함하고 상한과 같은 파일을 뺀다. 이전 PublicId를 넘기면 누락과 중복 없이 이어진다.
- **실패 목록.** 최신이 아닌 실패, 취소·대상 없음 실행, `PURGING`·`PURGED` 파일, `DELETING`·`DELETED` Space의 실행은 나오지 않고 `NextCursor` 발급에도 영향을 주지 않는다. 휴지통 파일과 보관된 Space·Mount의 실행은 나온다. 끝난 시각이 같은 실행을 지나는 페이지에서 누락과 중복이 없다. 형식이 틀린 cursor와 정렬 시각이 없는 cursor는 `CURSOR_INVALID`다. RP-104는 다른 Mount의 실행을 반환하지 않는다. 다른 schema version의 새 실행이나 cursor 밖의 더 최신 실행도 이전 실패를 가린다.
- **재시도 경합.** 두 연결로 보관·삭제와 재시도의 선후를 바꾼다. 상태 변경이 먼저면 잠금 뒤의 상태대로 404·409를 반환하며 FA-08은 보관을 허용한다. 재시도가 먼저면 잠근 행의 상태 변경은 커밋까지 기다린다. FA-06·08이 같은 실행을 재시도하면 한 요청만 성공한다.
- **재시도 감사.** RP-106은 SELECT 없이 새 실행의 생성 시각과 동일한 시각을 기록한다. 두 경로 모두 파일과 두 실행의 PublicId를 보존하며 FA-08만 사유를 담는다. 분석 이력을 지워도 파일로 감사를 찾을 수 있다.
- **탐지 감사.** 정상 완료와 부분 성공의 악성 판정 각각에 시스템 감사가 한 건 남는다. 반영 충돌 뒤 재시도·중복 전달로 늘지 않으며 파일 전이가 없으면 0건이다. 감사 포트가 빠지면 분석 그룹과 FA-03은 시작하지 않는다.
- **감사 공통.** RP-106·107을 트랜잭션 없이 호출하면 `InvalidOperationException`이다. 감사 등록·저장 실패 시 실행, 파일, Outbox와 감사가 함께 롤백되고 운영 경보가 발생한다. PostgreSQL 커밋 직후 응답이 유실되면 저장된 변경이 유지되고 커밋 결과 불명 경보만 발생한다.
- **썸네일.** `PARTIAL`로 반영된 `IMAGE`·`VIDEO` 뒤에 최신 실행이 `PENDING`·`PROCESSING`·`FAILED`여도 반영된 종류로 생성한다. 포인터 없음, 종류 없음, 미지원 종류와 조회 장애를 구분한다.
- **처리 포트.** 각 어댑터의 테스트에서 시간 초과, 없는 원문, 손상된 원문, 연결 장애가 예외가 아니라 위의 오류 코드로 돌아오는지 확인한다. 같은 실행의 썸네일은 같은 key를 덮어쓰고, 없는 자산의 삭제는 성공이다.
