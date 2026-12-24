# File Repository

File 유즈케이스(FL-01~08)에 필요한 PostgreSQL 저장소 계약이다. 파일 조회와 변경 등록, 분석·태그 일괄 조회, 접근 판정 조회, 스캔 설정 조회, Worker·관리자용 파일 조회를 다룬다. Content·Share·Tag·Trash 유즈케이스도 이 문서의 포트를 같은 계약으로 쓰며, 유즈케이스별 호출 경로는 [저장소 계약](#저장소-계약) 표에 있다. 잠금·폴더 조회·조상 사슬·이름 확인(RP-29~31·34)은 [Folder Repository](folder-repositories.md#저장소-계약)의 포트를 그대로 쓴다. [File 유즈케이스](../use-cases/file-use-cases.md#core-구현-계약) · [콘텐츠 테이블](../../.llm/database/content.md#files) · [공통 Repository 계약](persistence-repositories.md#공통-계약)

RP-36~44와 RP-68은 Core 포트와 scoped DI 등록이 있다. FL-01·02와 Content·Share·Tag·Trash 유즈케이스는 RP-36~40을 이미 쓰며, RP-41~44도 PostgreSQL 조회로 구현했다. RP-38은 삭제되지 않은 연결의 `ACTIVE` Tag를 한 번에 읽는 Tag projection을 구현했고, 분석 projection은 후속 작업이다. RP-40은 `MalwareScanPolicy.Default`를 반환하며 시스템 설정 저장소·TTL은 후속 작업이다. 착수 조건과 순서는 후속 유즈케이스의 [파일 분석과 태그 표시](../decisions/follow-up-use-cases.md#파일-분석과-태그-표시)와 [바이러스 스캔 설정](../decisions/follow-up-use-cases.md#바이러스-스캔-설정)에 있다. `files`·`file_analyses`의 EF 모델과 native enum, 두 `latest_*_analysis_id`의 같은 파일 복합 외래 키를 등록했다. [FileEntity](../../src/CloudSharp.Infrastructure/Persistence/Entities/FileEntity.cs) · [FileConfiguration](../../src/CloudSharp.Infrastructure/Persistence/Configurations/FileConfiguration.cs) · [FileAnalysisConfiguration](../../src/CloudSharp.Infrastructure/Persistence/Configurations/FileAnalysisConfiguration.cs)

## 유즈케이스별 포트

| 유즈케이스 | 트랜잭션·잠금 | 포트 호출 순서 |
|---|---|---|
| FL-01 상세 | 없음 | RP-36 → 부모가 있으면 부모로 RP-31 → RP-38 → RP-40 |
| FL-02 변경 | RP-29 공유 | RP-29 → RP-12 → RP-36 → 현재 부모가 있으면 현재 부모로 RP-31 → 목적지 폴더를 보냈으면 목적지로 RP-30·31 → 이름이나 위치가 바뀌면 RP-34 → RP-37 `UpdateAsync` → 저장 → RP-38 → RP-40 |
| FL-03 정책 호출자 (SH-02·10·11) | 호출자의 트랜잭션을 따른다 | RP-39 → 식별자와 상태 확인을 통과하면 RP-40 → 원문 접근 정책 적용 |
| FA-02 메타데이터·썸네일 반영 | 쓰기 트랜잭션, 항목과 Space 잠금 | RP-39 `FindByIdForUpdateAsync` → 최신 상태로 반영 여부 결정 → 반영 가능한 결과만 RP-68 |
| FL-04 검사 결과 반영 | 쓰기 트랜잭션, 명시적 잠금 없음 | RP-39 `FindByIdAsync` → 판정을 기록하면 RP-37 `UpdateAsync` → 악성 전이면 RP-107 → 분석 완료·Outbox와 함께 저장 |
| FL-05 재검사 시작 | FA-06·08의 쓰기 트랜잭션과 잠금 | 호출자가 RP-39 `FindByIdForUpdateAsync`로 읽은 파일과 RP-40으로 적격성 확인 → RP-37 `UpdateAsync` → 새 실행·재시도 감사·Outbox와 함께 저장 |
| FL-06 관리자 조회 | 없음 | 목록은 RP-43. 상세는 RP-42 → 부모가 있으면 부모로 RP-31 → RP-38 → RP-40 |
| FL-07 격리 해제 | 쓰기 트랜잭션, 잠금 없음 | RP-42 → 이미 해제한 파일이 아니면 RP-37 `UpdateAsync` → AuditEvent·Outbox와 함께 저장 → 부모가 있으면 부모로 RP-31 → RP-38 → RP-40 |
| FL-08 스캔 중지 처리 | batch마다 쓰기 트랜잭션, 잠금 없음 | RP-44 → 파일마다 RP-37 `UpdateAsync` → 분석 취소와 함께 저장 |

[원문 접근 정책(FL-03)](../use-cases/file-use-cases.md#접근-판정-fl-03)은 직접 포트를 호출하거나 잠금을 획득하지 않는다. RP-12는 [Space Repository](space-repositories.md#저장소-계약)의 `ISpaceAuthorizationReader`로, 잠근 뒤 Space 상태를 다시 읽는다. 분석 완료·계획·취소와 AuditEvent 기록은 [이 문서 밖의 포트](#이-문서-밖의-포트)가 맡는다. 파일 이벤트는 [공통 적재 경로](../adr/outbox-worker.md#이벤트-수집과-적재)에서 저장한다. FL-04의 탐지 감사와 FL-05 호출자의 잠금·감사는 [File Analysis Repository](file-analysis-repositories.md#감사-등록-공통-규칙)가 정한다.

## 저장소 계약

| ID    | 작업·Core 포트                                                                                                                  | 주요 호출 경로·입력                                                                                                                                   | 결과와 계약                                                                                                                                                                                                                                                                          | 현황                                    |
| ----- | --------------------------------------------------------------------------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ------------------------------------- |
| RP-36 | 파일 조회 · [IFileReader](../../src/CloudSharp.Core/Abstractions/Persistence/Files/IFileReader.cs)                              | FL-01·02, TG-07, TR-02~04·06·07 · Mount 내부 ID, 파일 PublicId                                                                                    | 같은 Mount의 `directory_entries`(`FILE`)와 `files`를 읽는다. `File`과 부모 PublicId(최상위는 `null`)를 `FileReadSnapshot`으로 반환한다. 없는 PublicId, 다른 Mount의 파일, 폴더 PublicId는 `null`이다. `PURGING`·`PURGED` 파일도 반환하며, 공개 여부는 UseCase가 판단한다.                                                          | 구현                                    |
| RP-37 | 파일 변경 등록 · [IFileWriter](../../src/CloudSharp.Core/Abstractions/Persistence/Files/IFileWriter.cs)                           | FL-02, TG-07, TR-02~04·06·07(`UpdateAsync`). 후속으로 FL-04·05·07·08, TG-08(`UpdateAsync`)과 Upload finalize(`AddAsync`) · 변경한 `File`과 조회 때 관찰한 버전 | `UpdateAsync`는 `directory_entries`와 `files`의 변경을 등록하며, 관찰한 버전을 EF 동시성 원본 값으로 둔다. 버전 열은 `directory_entries`에만 있으므로, 검사 상태만 바뀌어도 그 행의 버전으로 충돌을 검사한다. `AddAsync`는 Upload finalize를 구현할 때 더한다. 저장은 UseCase가 Unit of Work에 요청한다.                                                     | UpdateAsync 구현 · AddAsync 후속          |
| RP-38 | 분석·태그 일괄 조회 · [IFileAnnotationReader](../../src/CloudSharp.Core/Abstractions/Persistence/Files/IFileAnnotationReader.cs)    | FL-01·02, CT-01~04, SH-08~10, TG-07. 후속으로 FL-06·07 · 파일 내부 ID 집합                                                                              | 요청한 ID별로 반영된 `METADATA` 결과의 미리보기 종류, 반영된 `THUMBNAIL` 결과 유무, 최신 `METADATA` 분석 상태, 삭제되지 않은 연결이 가리키는 `ACTIVE` Tag를 `FileAnnotationSnapshot`으로 반환한다. 결과에서 빠진 ID에는 UseCase가 빈 값을 적용한다. 현재는 Tag만 projection하며, 분석 필드는 `LatestMetadataStatus = null`, `AppliedMetadata = null`, `HasAppliedThumbnail = false`로 반환한다.                                                         | 태그 projection 구현 · 분석 projection 후속 |
| RP-39 | 접근 판정 조회 · [IFileAccessReader](../../src/CloudSharp.Core/Abstractions/Persistence/Files/IFileAccessReader.cs)               | SH-02·10(`FindByPublicIdAsync`), SH-11·FA-01~03(`FindByIdAsync`), FA-02 결과 반영과 FA-06·08 재시도(`FindByIdForUpdateAsync`). Mount 내부 ID와 파일 PublicId, 또는 파일 내부 ID | 파일, 부모부터 최상위까지의 조상 사슬, Space·Mount 상태를 한 SQL 문장으로 읽어 `FileAccessReadSnapshot`으로 반환한다. `FindByIdForUpdateAsync`는 조회 전에 별도 문장으로 파일 항목과 Space를 잠근다. 사슬은 RP-31과 같은 순서와 필드이며, 최상위 파일은 빈 목록이다. 지정 Mount 밖의 파일, 없는 ID, 폴더는 `null`이다. 파일·조상·Space·Mount의 상태로 거르지 않는다. 호출자가 식별자와 소속을 대조하고 용도에 맞는 상태 정책을 적용한다. | 구현 |
| RP-40 | 스캔 설정 조회 · [IMalwareScanPolicyReader](../../src/CloudSharp.Core/Abstractions/Persistence/Files/IMalwareScanPolicyReader.cs) | FL-01·02, CT-01~04, SH-02·08~11. 후속으로 FL-05~07과 Upload finalize · 없음                                                                          | 시스템 설정의 스캔 사용 여부와 대응 단계를 `MalwareScanPolicy`로 반환한다. 저장된 설정이 없으면 `MalwareScanPolicy.Default`(스캔 꺼짐, `WARN`)다. Infrastructure가 짧게 캐시하며, 설정 저장소와 TTL은 시스템 설정 설계에서 정한다.                                                                                                             | 설정 저장소 부재: Default 반환 · 저장소·TTL 후속    |
| RP-41 | 내부 ID 파일 조회 · [IFileReader](../../src/CloudSharp.Core/Abstractions/Persistence/Files/IFileReader.cs) | `FindByIdAsync`에 파일 내부 ID. 현재 Core 호출자 없음 | Mount 범위 없이 `Result<File?>`로 읽는다. 없는 ID와 folder ID는 `null`이다. `PURGING`·`PURGED` 파일도 반환한다. FL-04·05와 TG-08은 RP-39에서 읽은 파일을 사용한다. | 구현 |
| RP-42 | 관리자 파일 조회 · [IAdminFileReader](../../src/CloudSharp.Core/Abstractions/Persistence/Files/IAdminFileReader.cs)                | FL-06 상세, FL-07 · `FindByPublicIdAsync`에 파일 PublicId                                                                                          | Mount 범위 없이 `File`, Space·Mount PublicId, nullable 부모 PublicId를 `AdminFileReadSnapshot` 한 건으로 읽는다. 없는 PublicId와 folder PublicId는 `null`이며, `PURGING`·`PURGED` 파일과 `DELETING`·`DELETED` Space의 파일도 반환하므로 상세 404 정책은 UseCase가 적용한다.                                               | 구현                                    |
| RP-43 | 탐지 파일 목록 조회 · [IAdminFileReader](../../src/CloudSharp.Core/Abstractions/Persistence/Files/IAdminFileReader.cs)              | FL-06 목록 · `ReadAsync`에 검사 상태(기본 `MALICIOUS`), 해제 여부, cursor, 한도                                                                              | Space 구분 없이 검사 상태와 `malware_released_at`의 null 여부로 거르고, `PURGING`·`PURGED` 파일과 `DELETING`·`DELETED` Space의 파일은 제외한다. 생성 시각 내림차순, PublicId 내림차순의 keyset 페이지로 파일·Space·Mount PublicId, 이름, 크기, 수명 주기, 검사 상태, 해제 시각, 생성 시각을 반환한다. 잘못된 cursor와 정렬 시각이 없는 cursor는 `CURSOR_INVALID`다. | 구현                                    |
| RP-44 | 스캔 대기 파일 조회 · [IScanPendingFileReader](../../src/CloudSharp.Core/Abstractions/Persistence/Files/IScanPendingFileReader.cs)  | FL-08 · `ReadAsync`에 기준 시각과 batch 크기                                                                                                          | 기준 시각보다 먼저 계획된 `PENDING`·`PROCESSING` `MALWARE_SCAN` 분석을 `created_at ASC, id ASC`로 읽고, 분석마다 `AnalysisId`와 대응 `File`을 담는다. 같은 파일의 적격 분석 여러 건은 각각 반환한다. 호출자가 모든 batch에 원래 기준 시각을 전달하므로 처리 중 스캔을 다시 켜도 그 뒤의 검사는 담지 않는다.                                                            | 구현                                    |
| RP-68 | 분석 결과 포인터 갱신 · [IFileAnalysisResultPointerWriter](../../src/CloudSharp.Core/Abstractions/Persistence/FileAnalyses/IFileAnalysisResultPointerWriter.cs) | FA-02 결과 반영 · `TryAdvanceAsync`에 저장된 `COMPLETED`·`PARTIAL` 실행(`METADATA` 또는 `THUMBNAIL`) | 활성 트랜잭션에서 포인터가 비어 있거나 가리키는 실행보다 순서가 클 때만 `files`의 해당 포인터를 옮긴다. 옮겼는지와 직전 포인터가 비어 있었는지를 바로 반환한다. 파일 버전과 다른 열은 바꾸지 않는다. | 구현 |

## 잠금과 트랜잭션

- **Mount 잠금.** FL-02는 트리 위치를 변경할 때 RP-29를 쓴다. 파일에는 하위 항목이 없어 순환이 생기지 않으므로, 부모를 바꿀 때도 공유 잠금이다. 목적지 폴더의 이동과 휴지통 요청은 배타 잠금을 쓰므로 이 잠금과 직렬화된다. 잠금 뒤의 조회는 먼저 커밋된 이동, 휴지통 요청, Mount 보관을 읽는다. [Folder 잠금](folder-repositories.md#잠금과-트랜잭션)
- **수동 재시도.** FA-06은 RP-29로 Mount를 공유 잠금한 뒤 실행을 조회한다. FA-06·08 모두 RP-39 `FindByIdForUpdateAsync`로 파일 항목과 Space를 잠근 뒤 상태를 확인한다. FL-05는 호출자가 읽은 파일을 사용한다. [재시도 순서](file-analysis-repositories.md#계획과-재시도의-트랜잭션)
- **낙관적 동시성.** FL-04·05·07·08은 관찰한 파일 버전을 RP-37에 넘긴다. 저장 시 충돌하면 `PRECONDITION_FAILED`로 롤백한다. FL-04는 결과 반영을, FL-08은 해당 batch를 다시 시도한다. Worker 처리 실패가 확정되면 [해당 그룹에서 격리한다](../adr/outbox-worker.md#장애별-동작). FL-05의 호출자는 잠금부터 한 번 더 시도하고 두 번째 충돌에는 409 `REQUEST_CONFLICT`를 반환한다. FL-07은 412를 반환한다.
- **행 잠금 순서.** 한 파일의 `directory_entries` 행을 `files` 행보다 먼저 잠근다. RP-37의 저장은 EF가 이 순서로 UPDATE를 보낸다. `files`만 바꾸는 RP-68과 두 행을 함께 잠그는 [RP-67](worker-job-repositories.md#업무-복구용-조회)도 항목 행부터 잠근다. 순서가 엇갈리면 같은 파일의 검사 판정과 메타데이터가 동시에 반영될 때 교착된다.
- **트랜잭션 요구.** 쓰기 포트 RP-37·68과 RP-39의 `FindByIdForUpdateAsync`는 활성 트랜잭션이 없으면 `InvalidOperationException`을 던진다. 나머지 조회는 트랜잭션 밖에서도 호출할 수 있다.
  - 트랜잭션 안에서 호출한 조회는 같은 연결에서 실행된다. 그래서 같은 트랜잭션에서 저장하고 아직 커밋하지 않은 변경도 읽는다. TG-07은 태그 연결을 저장한 뒤 RP-38로 응답의 태그를 읽고, FL-02는 저장한 뒤 RP-38·40으로 응답을 만든다.
- **접근 판정.** RP-39의 `FindByPublicIdAsync`·`FindByIdAsync`는 자체적으로 잠금을 요청하지 않고 한 SQL 문장으로 읽는다. 판정 직후 커밋된 휴지통 요청이나 탐지는 이미 시작된 응답을 끊지 않으며, 다음 Range 요청부터 반영된다.
- **분석 결과 반영과 재시도.** RP-39의 `FindByIdForUpdateAsync`는 `directory_entries`를 `FOR NO KEY UPDATE`로, `spaces`를 `FOR SHARE`로 잠근 뒤 별도 SQL 문장으로 `FindByIdAsync`와 같은 내용을 읽는다. 대기 중 커밋된 파일 버전과 검사 상태를 함께 읽고 트랜잭션이 끝날 때까지 영구 삭제와 Space 상태 변경을 막는다. Mount 상태는 읽기만 하므로 FA-06의 RP-29 잠금이 별도로 필요하다.

## 조회

- **파일.** RP-36·41·42는 공용 `ExecuteReadAsync`와 `AsNoTracking`으로 `directory_entries`와 `files`를 조인해 읽고, `FileEntity`의 `ToDomain()`으로 복원한다. `files`와 조인하므로 폴더 행은 나오지 않는다. 부모 PublicId는 RP-30처럼 같은 Mount의 부모 항목에서 함께 읽는다.
  - 저장값이 `File.Reconstitute`의 조건(빈 storage 참조, 음수 크기, `MALICIOUS`가 아닌 파일의 해제 시각 등)을 어기면 예외를 호출자에게 그대로 전파한다.
  - `File`을 반환하는 RP-39와 다른 도메인의 포트(`IShareLinkAccessReader`, `ITrashTreeReader`)도 같은 `FileEntity` 매핑으로 복원해, 복원 규칙을 한곳에 둔다(제안).
- **분석·태그.** RP-38은 호출 한 번에 요청한 ID 집합을 함께 읽고, 파일마다 조회를 반복하지 않는다. 목록·검색·공개 탐색이 페이지마다 이 포트를 한 번 부르기 때문이다.
  - 분석은 `files.latest_metadata_analysis_id`가 가리키는 결과의 `result_json`에서 미리보기 종류(`previewKind`)를 읽고, `latest_thumbnail_analysis_id`가 있으면 썸네일이 있다고 본다. 최신 `METADATA` 분석은 schema version과 관계없이 실행 순서(`execution_sequence`)가 가장 큰 실행이며, 상태로 거르지 않는다. 재분석 중에도 반영된 결과는 유지되므로, 반영된 결과와 최신 상태는 서로 다른 분석에서 올 수 있다. [FileAnalysis 공통 규칙](../use-cases/file-analysis-use-cases.md#공통-규칙) [RP-108](file-analysis-repositories.md#반영된-메타데이터-rp-108)과 반영된 메타데이터의 조회·매핑을 공유하되 RP-38은 일괄 조회를 유지한다.
  - 태그는 `file_tags`의 삭제되지 않은 연결을 `ACTIVE` Tag와 조인해 읽으며, 파일 기준 부분 유일 인덱스 `(file_id, tag_id)`를 쓴다. 정렬과 중복 제거는 Core(`FileUseCaseSupport.ProjectTags`)가 하므로 저장소는 정렬하지 않는다.
  - 현재 Tag projection은 빈 입력이면 SQL 없이 빈 사전을 반환하고, 그 밖에는 한 SQL 문장으로 읽는다. 활성 태그가 없는 파일은 결과에서 생략하며, 분석 필드는 `LatestMetadataStatus = null`, `AppliedMetadata = null`, `HasAppliedThumbnail = false`로 둔다.
  - 분석 projection을 구현하기 전에는 완료된 METADATA·THUMBNAIL 행이 있어도 위 분석 필드를 채우지 않는다.
- **접근 판정.** RP-39는 `FindByPublicIdAsync`이면 `ux_directory_entries_public_id`로, `FindByIdAsync`이면 PK로 파일 행을 찾는다. 그다음 부모부터 RP-31과 같은 재귀 조회로 사슬을 읽고, `mounts`·`spaces`의 상태를 같은 문장에서 조인한다. 사슬의 100개 상한과, 그 안에서 최상위에 닿지 못하면 `InvalidOperationException`을 던지는 규칙도 RP-31과 같다.
- **스캔 설정.** RP-40은 목록 페이지와 Range 요청마다 호출되므로 설정 저장소가 생기면 Infrastructure가 짧게 캐시한다. 설정을 바꾼 직후 캐시 TTL 동안은 이전 값이 쓰일 수 있으며, File 유즈케이스는 이 지연을 허용한다. [악성 코드 대응](../use-cases/file-use-cases.md#악성-코드-대응)
  - 시스템 설정 저장소가 없는 현재는 DB 조회나 캐시 없이 `Default`를 반환한다. 설치 직후의 값과 같다.
- **관리자 상세·목록.** RP-42는 `files`·`directory_entries`·`mounts`·`spaces`와 부모 항목을 한 SQL 문장으로 조인하며 수명 주기와 Space 상태로 거르지 않는다. RP-43은 `PURGING`·`PURGED` 파일과 `DELETING`·`DELETED` Space의 파일을 제외하고 `directory_entries.created_at DESC, public_id DESC`로 정렬한다. cursor는 마지막 반환 항목의 두 정렬 값을 담고, 다음 페이지는 그 위치보다 뒤인 행만 읽는다. `limit + 1`번째 행이 있을 때만 다음 cursor를 발급한다.
  - 설계된 `idx_files_scan_status`는 `files(scan_status, id)`라서 RP-43의 정렬을 돕지 않는다. `MALICIOUS`는 적어 문제가 작지만, `PASSED`처럼 많은 상태로 거르면 페이지마다 정렬 비용이 커진다. 사용량에 맞춰 [SQL 벤치마크](../../benchmarks/sql/README.md)로 실행 계획을 확인하고 인덱스를 정한다.
- **스캔 대기.** RP-44는 `file_analyses`·`files`·`directory_entries`를 공유 키로 조인하고 분석 `created_at ASC, id ASC`로 정렬한다. 각 분석을 별도 결과로 반환하므로 같은 File이라도 매번 독립 snapshot을 만든다. 조회는 쓰기를 수행하지 않으며 호출자의 활성 트랜잭션이 있으면 그 연결과 트랜잭션을 사용한다.
  - 대기 검사는 부분 인덱스 `idx_file_analyses_waiting_scan`에서 계획 순서대로 읽고 batch 크기에서 멈춘다. `(status, created_at, id)`는 두 상태로 찾으면 계획 순서를 주지 못해, batch마다 남은 대기 분석을 모두 정렬하기 때문이다. 부분 인덱스는 쿼리에 같은 조건이 상수로 있어야 쓰이므로, 유형·상태 조건을 매개변수로 바꾸지 않는다. [콘텐츠 테이블](../../.llm/database/content.md#file_analyses)

## 저장

- **변경.** RP-37의 `UpdateAsync`는 같은 ID의 추적 엔티티가 있으면 재사용하고, 없으면 매핑해 갱신 대상으로 등록한다. 바뀐 값이 없어도 버전 열을 갱신 대상으로 두어, 저장할 때 버전을 검사한다. RP-35와 같은 방식이다.
  - `files`에서는 File이 바꾸는 `scan_status`·`malware_released_at`만 갱신 대상으로 둔다. storage 참조·크기·MIME·checksum은 생성 후 바뀌지 않는다. `latest_metadata_analysis_id`·`latest_thumbnail_analysis_id`는 RP-68만 쓰는 열이며, `File` 도메인에 없다.
  - 그래서 `directory_entries` 행은 RP-35처럼 전체를 갱신 대상으로 둬도 되지만, `files` 행을 `DbSet.Update`로 등록하면 안 된다. 모든 열이 갱신 대상이 되어 최신 분석 참조를 `null`로 덮어쓰기 때문이다.
  - 도메인에는 Mount를 바꾸는 행위가 없으므로 Mount는 바뀌지 않는다. 다른 Mount의 snapshot을 넘기는 것은 호출자의 programmer error이며 포트 계약 밖이다.
- **결과 포인터.** RP-68은 옮겼는지를 같은 트랜잭션에서 바로 알려야 하므로 변경을 등록하지 않고 조건부 UPDATE를 즉시 실행한다. 항목 행을 [먼저 잠그고](#잠금과-트랜잭션) 비교하므로, 먼저 커밋된 더 새로운 결과를 되돌리지 않는다. `MALWARE_SCAN`이나 결과가 없는 실행을 넘기면 `ArgumentException`이다.
- **추가.** Upload finalize를 구현할 때 `AddAsync`를 더한다. RP-35의 `AddAsync`처럼 `FileEntity.FromDomain`으로 `directory_entries`(`FILE`) 행과 `files` 행을 함께 등록하며, DB가 생성한 공통 ID는 저장할 때 `files` 행에 전달된다.
- **저장 오류.** Unit of Work는 `ux_entries_parent_name_live` 위반을 `CONTENT_NAME_CONFLICT`로 바꾸며, File 유즈케이스는 이를 `FILE_NAME_CONFLICT`로 다시 바꾼다. 버전 충돌은 `PRECONDITION_FAILED`다. `files`의 CHECK(해제 시각은 `MALICIOUS`에만 있음) 위반은 도메인이 먼저 막으므로, 생기면 내부 제약 실패로 남는다. [저장 오류 변환](../../src/CloudSharp.Infrastructure/Persistence/Transactions/README.md#저장-오류-변환)
- **스키마.** `files`·`file_analyses`의 EF 엔티티·Configuration과 native enum 매핑을 등록했다. 실행 순서의 유일 키는 `(file_id, analysis_type, execution_sequence)`다. 나머지 열·제약·인덱스는 [콘텐츠 테이블](../../.llm/database/content.md#files)을 따르며, `access_status` 대신 `malware_released_at`과 그 CHECK를 둔다. 두 `latest_*_analysis_id`는 `(analysis_id, file_id)`가 `file_analyses(id, file_id)`를 가리키는 복합 외래 키이며 삭제를 RESTRICT로 제한한다. [File 선행 변경](../use-cases/file-use-cases.md#선행-변경)
- **등록.** 구현을 마친 포트만 [AddPostgreSqlPersistence](../../src/CloudSharp.Infrastructure/Persistence/DbContext/PersistenceServiceCollectionExtensions.cs)에 scoped로 등록한다. UseCase는 생성자의 포트가 모두 등록되어야 동작하며, 그 전에는 `DEPENDENCY_UNAVAILABLE`을 반환한다. 스켈레톤을 등록하면 이 결과가 예외로 바뀐다. RP-12·29~31·34, Unit of Work의 이름 위반 변환, 실행기, `IClock`은 이미 등록되어 있다. 유즈케이스별로 더 필요한 포트는 다음과 같다.
  - FL-01: RP-36·38·40
  - FL-02: RP-36·37·38·40
  - CT-01~04: RP-38·40과 [Content Repository](content-repositories.md#저장소-계약)의 RP-45·47
  - TG-07: RP-36·37·38과 [Tag Repository](tag-repositories.md#저장소-계약)의 `ITagReader`·`IFileTagReader`·`IFileTagWriter`
  - TR-02~04·06·07: RP-36·37과 Trash 포트
  - SH-02·11은 RP-39·40, SH-08·09는 RP-38·40, SH-10은 RP-38·39·40이 필요하다. 모두 ShareLink 포트도 함께 필요하다.
  - RP-38(태그 projection)과 RP-40(`Default`)이 구현되어 있다. RP-38의 분석 projection은 후속 작업이다.

## 이 문서 밖의 포트

File 유즈케이스가 쓰지만 다른 문서나 후속 설계가 계약을 정하는 포트다.

| 포트 | 쓰는 유즈케이스 | 계약을 정하는 곳 |
|---|---|---|
| RP-12 `ISpaceAuthorizationReader` | FL-02 | [Space Repository](space-repositories.md#저장소-계약) |
| RP-29~31·34 잠금, 폴더 조회, 조상 사슬, 이름 확인 | FL-01·02·06·07 | [Folder Repository](folder-repositories.md#저장소-계약) |
| 분석 완료·계획·취소 | FL-04·05·08 | [FileAnalysis 유즈케이스의 Core 구현 계약](../use-cases/file-analysis-use-cases.md#core-구현-계약) |
| RP-106·107 수동 재시도·악성 탐지 감사 | FA-06·08(FL-05 포함), FL-04 | [File Analysis Repository](file-analysis-repositories.md#감사-등록-공통-규칙) |
| AuditEvent 기록 | FL-07 | AuditEvent 저장소 설계 |
| 저장소 객체 확인·삭제(`IFileStorageObjectChecker`·`ITrashFileStorageDeleter`) | 다운로드 grant 발급(SH-10 포함), TR-06 | Storage adapter. FL-03은 DB에 기록된 상태만 판정하고, 객체 확인은 호출자가 한다 |

## 정할 것

- RP-40의 설정 저장소와 캐시 TTL, RP-44의 기준 시각(스캔을 끈 시각)을 기록할 위치. 시스템 설정 설계에서 정한다. RP-44 조회는 전달받은 기준 시각을 그대로 사용한다.

## 검증 기준

PostgreSQL 통합 테스트로 다음을 확인한다.

- **파일 조회.** 다른 Mount의 파일 PublicId와 폴더 PublicId는 `null`이다. `PURGED` 파일은 그대로 읽는다. 최상위 파일의 부모 PublicId는 `null`이다. storage 참조, 크기, MIME, checksum, 검사 상태, 해제 시각, 버전을 그대로 복원한다.
- **변경.** 다음을 확인한다.
  - 트랜잭션 밖에서 호출하면 예외이고, 저장 전에는 DB에 반영되지 않는다.
  - 오래된 버전과 바뀐 값이 없는 갱신 모두 버전을 검사한다.
  - 검사 상태만 바꿔도 `directory_entries`의 버전이 오르므로, 같은 버전에서 시작한 이름 변경은 `PRECONDITION_FAILED`다.
  - 추적 중인 파일과 추적하지 않은 파일 모두, 갱신 뒤에도 storage 열과 `latest_*_analysis_id`가 그대로다.
  - 서로 다른 파일을 같은 위치에 같은 이름으로 동시에 옮기면 하나는 `CONTENT_NAME_CONFLICT`다.
  - 같은 트랜잭션에서 저장한 뒤 다시 갱신할 수 있다.
- **결과 포인터.** RP-68은 순서가 더 큰 결과로만 옮기고 파일 버전을 유지하며, 롤백하면 포인터도 되돌아간다. 같은 파일의 검사 판정 저장과 동시에 실행해도 교착되지 않는다.
- **분석·태그.** Tag projection은 삭제된 연결과 `DELETED` Tag를 빼고, 요청하지 않은 파일과 태그가 없는 파일을 결과에서 생략한다. 사용자·자동 연결을 같은 기준으로 읽고 PublicId·두 이름·색상을 보존한다.
  - 요청 파일 수가 늘어도 Tag 조회 SQL 명령 수가 일정한지, 같은 트랜잭션에서 저장한 교체 연결은 커밋 전에 같은 scope에서만 보이고 독립 scope는 커밋 뒤에 보는지 확인한다.
  - RP-38의 분석 projection을 구현할 때 반영된 결과의 미리보기 종류와 썸네일 유무를 확인한다. 반영된 결과 없이 최신 분석이 `FAILED`인 경우도 확인한다.
- **접근 판정.** 사슬은 부모부터 최상위까지의 순서이고, 최상위 파일은 빈 목록이다. `ARCHIVED` Space·Mount, `PURGED` 파일, `TRASHING` 조상을 그대로 반환한다. 다른 Mount의 PublicId와 폴더 ID는 `null`이다. SQL로 넣은 순환 부모 참조와 101단계 사슬은 `InvalidOperationException`이다. 두 메서드 모두 SQL 명령을 하나만 보낸다.
- **스캔 설정.** 저장된 설정이 없으면 `Default`다. 설정 저장소를 만든 뒤에는 TTL 안에서는 이전 값을, TTL 뒤에는 바뀐 값을 읽는지 확인한다.
- **Internal ID·관리자 상세.** RP-41은 Mount 범위 없이 저장된 File을 복원하고 없는 ID와 folder ID는 `null`이다. RP-42는 한 SQL 문장으로 File과 위치 PublicId를 읽고, `PURGING`·`PURGED`를 포함한 수명 주기와 모든 시각을 보존한다.
- **관리자 목록.** RP-43은 `ACTIVE`·`ARCHIVED` Space에서 검사 상태·해제 필터에 맞는 파일을 반환한다. 페이지 한도를 적용하기 전에 `PURGING`·`PURGED` 파일과 `DELETING`·`DELETED` Space의 파일을 제외한다. 제외한 파일은 다음 cursor 발급 여부에도 영향을 주지 않는다. 생성 시각과 PublicId가 모두 내림차순이며, 동률·삭제된 경계 행·마지막 페이지에서도 누락과 중복이 없다. 잘못된 cursor와 정렬 시각이 없는 cursor는 `CURSOR_INVALID`다.
- **스캔 대기.** RP-44는 기준 시각 이전의 적격 분석만 `created_at ASC, id ASC`로 반환하고, 한 파일의 적격 분석 여러 건을 각각 반환한다. 다음 batch에 원래 기준 시각을 쓰면 그 뒤에 추가한 분석을 제외하며, 조회가 파일·분석 행을 바꾸지 않음을 확인한다.
