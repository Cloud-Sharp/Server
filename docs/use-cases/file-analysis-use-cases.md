# FileAnalysis 유즈케이스

CloudSharp Production v1에서 파일마다 바이러스 검사(`MALWARE_SCAN`), Magika 파일 유형 판별(`METADATA`), 썸네일(`THUMBNAIL`)을 계획하고 Worker가 실행해 결과를 파일에 반영하는 유즈케이스를 다룬다. 파일 생성 뒤의 분석 계획, 실행의 점유·결과 기록·반영, 실패의 재시도와 멈춘 실행의 복구, 스캔을 끈 뒤의 검사 취소, 그리고 재분석 권한을 가진 사용자와 시스템 어드민의 실패 조회와 재시도가 대상이다. 검사 판정에 따른 접근 제한과 상세·목록의 표시는 [File 유즈케이스](file-use-cases.md#악성-코드-대응)가, 자동 태그의 Tag 찾기·생성 규칙은 [Tag 유즈케이스](tag-use-cases.md#자동-태그-적용-tg-08)가 맡으며, 이 문서는 그 단계들을 부르는 실행 흐름과 분석 쪽 규칙을 정한다. [FileAnalysis 도메인 설계](../../.llm/domains/file-analysis.md) · [콘텐츠 테이블](../../.llm/database/content.md#file_analyses) · [업로드 후처리](../../.llm/pipeline/upload.md#5단계--후처리) · [WorkerJob 도메인](../../.llm/domains/worker-job.md) · [바이러스 스캔 정책](../decisions/virus-scan-policy.md) · [권한 계약](../../contracts/permissions/README.md#콘텐츠전송-endpoint) · [FileAnalysis 도메인 코드](../../src/CloudSharp.Core/Domain/FileAnalyses/FileAnalysis.cs)

[FileAnalysis](../../src/CloudSharp.Core/Domain/FileAnalyses/FileAnalysis.cs)가 생성·재예약·종료 이벤트를 기록한다. [FileAnalysisWriter](../../src/CloudSharp.Infrastructure/Persistence/Repositories/FileAnalyses/FileAnalysisWriter.cs)가 변경을 등록하고 공통 수집기에 전달한다. FA-03에서 상태 변경 없이 다시 전달할 때만 수집기를 직접 호출한다. 파일 검사 판정과 자동 태그 변경은 파일·태그 저장소에서 수집한다. FA-01·02·04는 [분석 세 그룹의 처리기](worker-job-use-cases.md#업무별-호출)가, FA-03은 주기 Worker가 부른다. 검사기·Magika·썸네일 어댑터, 미리보기 종류·자동 태그 색상 정책과 악성 탐지 감사 포트를 모두 연결해야 [세 그룹이 열린다](../adr/consumer-group-execution.md#활성화-조건).

이 문서의 [분석 기본값](#분석-기본값)과 [저장소 기본값](../repositories/file-analysis-repositories.md#저장소-기본값)은 확정한 설계다. 코드와 스키마에 남은 작업은 [선행 변경](#선행-변경)에, 설계가 더 필요한 사항은 [추가로 정할 항목](#추가로-정할-항목)에 정리했다.

## 공통 규칙

- **행위자.** FA-01~04의 행위자는 시스템(Worker)이다. FA-05·06의 행위자는 활성 계정의 Session 사용자이며 MCP에는 열지 않는다(기본값 15). FA-07·08은 `/api/v2/admin/**`의 관리자 공통 정책(`SystemAdminSessionOnly`, 변경 사유 `reason` 필수, AuditEvent 기록)을 따른다(기본값 10). 사용자는 파일 상세·목록의 `scan`·`accessStatus`·`preview`·`tags`와 썸네일로 결과를 보며, 실행 이력·실행기·원인 코드는 일반 파일 응답에 나오지 않는다. [콘텐츠 API](../../.llm/api/content-transfer.md#10-데모-대비) · [계약 검증](../../.llm/api/validation.md)
- **재분석 권한(기본값 15).** FA-05·06은 Mount 범위 권한 `FILES_REANALYZE`를 요구한다. `MountAuthorizationFilter`가 Mount 유효 권한을 확인하고, 유즈케이스는 `AuthorizedMountContext`를 받는다. 권한 부족은 미존재와 같은 404로 마스킹한다(`maskPermissionDenied: true`). 조회는 Space와 Mount가 `ACTIVE`·`ARCHIVED`일 때, 재시도는 둘 다 `ACTIVE`일 때 허용한다.
  - 재시도는 검사기 부하를 만들고 파일의 검사 상태를 바꾸므로 가벼운 권한이 아니다. 기본 Role 중에는 ADMIN만 전체 권한 규칙으로 갖고, MEMBER·VIEWER에는 부여하지 않는다. Space 소유자와 활성 ADMIN은 모든 Mount에서 갖는다.
  - 다른 Role·사용자에게는 Mount 덮어쓰기로 그 Mount에서만 줄 수 있다. 덮어쓰기를 바꾸는 사람도 그 Mount에서 이 권한을 가져야 한다. `FILES_READ`가 없으면 `FILES_REANALYZE`도 무효다. 목록이 파일 이름을 보여 주기 때문이다.
  - DB에는 `SpacePermission` 비트 16(값 65536)으로 저장한다. [Space와 Mount 권한](../security/permissions.md)
- **실행.** `file_analyses` 행 하나가 실행 하나이고, Worker Job 하나가 실행 하나를 처리한다. 같은 파일·유형의 실행은 실행 순서(`executionSequence`)로 이어진다. 실패하거나 부분 성공한 실행을 다시 처리할 때는 그 행을 되돌리지 않고 다음 순서의 새 실행을 만든다. 새 실행의 순서는 그 파일·유형의 가장 큰 순서에 1을 더한 값이며, schema version이 바뀌어도 이어서 센다(기본값 2).
  - **최신 실행**은 파일·유형마다 순서가 가장 큰 실행이다. 미리보기 계산에 쓰는 "최신 `METADATA` 분석 상태"는 최신 `METADATA` 실행의 상태다.
  - **반영된 결과**는 `files.latest_metadata_analysis_id`·`latest_thumbnail_analysis_id`가 가리키는 결과다. 포인터는 지금 가리키는 결과보다 순서가 큰 결과로만 옮기므로, 재분석 중이거나 재분석이 실패해도 반영된 결과는 유지된다. `MALWARE_SCAN`은 포인터 없이 File의 검사 상태로 반영한다.
  - **끝나지 않은 실행**(`PENDING`·`PROCESSING`)은 파일·유형마다 많아야 하나다. 자동 재시도는 앞 실행을 끝내는 트랜잭션에서 다음 실행을 만들고, 재시도 요청(FA-06·08)은 최신 실행이 끝났을 때만 만든다. 같은 순서를 동시에 만들면 `(file_id, analysis_type, execution_sequence)` 유일성이 하나만 통과시킨다.
- **상태.** 실행은 아래처럼 바뀐다. `Start`는 시도 수(`Attempt`)를 1 올리고, `ScheduleRetry`로 만든 다음 실행은 앞 실행의 시도 수를 이어받는다. 그래서 시도 수는 자동 재시도로 이어진 실행들의 시작 횟수 합이다. `CancelMalwareScan`으로 끝난 실행은 `FAILED`와 `ANALYSIS_SCAN_DISABLED`를 남기며, 도메인이 다시 시도를 막는다.
- **분석 이벤트(기본값 18).** 실행을 끝내는 트랜잭션에 결과에 맞는 이벤트를 함께 기록한다. `COMPLETED`는 `FileAnalysisCompleted`, `PARTIAL`은 `FileAnalysisPartiallyCompleted`다. `FAILED`는 원인과 관계없이 `FileAnalysisFailed`다. 실행 실패, 시간 초과(FA-03), 대상 없음, 스캔 중지 취소(FA-04)가 모두 포함된다.

```mermaid
stateDiagram-v2
    [*] --> PENDING: 계획, 자동 재시도, 재시도 요청
    PENDING --> PROCESSING: Start (FA-02 점유)
    PROCESSING --> COMPLETED: Complete
    PROCESSING --> PARTIAL: CompletePartial
    PROCESSING --> FAILED: Fail (실행 실패, 시간 초과, 실행하지 않는 대상)
    PENDING --> FAILED: CancelMalwareScan (FL-08)
    PROCESSING --> FAILED: CancelMalwareScan (FL-08)
```

- **대상 상태.** 사용자 쓰기가 아니므로 파일이 휴지통에 있거나 Space·Mount가 보관 상태여도 실행하고 반영한다. 파일과 Space 상태에 따른 처리는 다음과 같다.

| 상태 | 실행 시작 (FA-02) | `MALWARE_SCAN` 판정 기록 (FL-04) | `METADATA`·`THUMBNAIL` 반영 | 자동 태그 (TG-08)·`THUMBNAIL` 계획 |
|---|---|---|---|---|
| 파일 `ACTIVE`·`TRASHING`·`TRASHED`·`RESTORING` | 실행 | 기록 | 반영 | 적용 |
| 파일 `PURGING` | 실행하지 않음 (기본값 11) | 기록 | 반영하지 않음 (기본값 11) | 적용하지 않음 |
| 파일 `PURGED` | 실행하지 않음 (기본값 11) | 기록하지 않음 | 반영하지 않음 | 적용하지 않음 |
| Space `DELETING`·`DELETED` | 실행하지 않음 (기본값 11) | 기록하지 않음 (기본값 11) | 반영하지 않음 (기본값 11) | 적용하지 않음 |

Space·Mount의 `ARCHIVED`는 `ACTIVE`와 같다. 파일 행은 그 파일의 분석 행을 지운 뒤에만 지울 수 있으므로(RESTRICT), 실행 행이 있는데 파일 행이 없는 경우는 없다. 실행 행이 없으면 Job은 아무것도 바꾸지 않는다.

- **검사 계획 조건.** `MALWARE_SCAN`은 파일의 검사 상태가 `PENDING`일 때만 계획한다. Upload finalize가 스캔 설정에 따라 `PENDING`과 `SKIPPED`를 정하므로 분석 쪽은 그 결과를 따른다. 계획할 때 스캔이 꺼져 있는 경우는 FA-01에서 다룬다(기본값 12). 스캔 설정은 `IMalwareScanPolicyReader`(RP-40)로 읽는다.
- **원문과 노출.** 분석 입력은 파일 내부 ID이고, Worker가 파일의 storage 참조로 처리 포트에 원문을 넘긴다. storage provider·key와 썸네일 자산의 key는 Core·Infrastructure 안에서만 쓰며 응답·로그·이벤트 payload에 넣지 않는다. 로그에는 실행·파일 PublicId, 유형, 순서, 시도 수, 원인 코드를 남기고 파일 내용은 남기지 않는다.
- **실행기 기록.** 실행의 `Provider`·`ModelVersion`에는 계획할 때 Worker 설정의 실행기 이름과 버전을 기록한다. 자동 재시도는 앞 실행의 값을 이어받는다(기본값 7).

## 유즈케이스 목록

`S`는 `/api/v2/spaces/{spacePublicId}`, `M`은 `S/mounts/{mountPublicId}`다.

| ID | 유즈케이스 | 사용 주체 | API·전달 | 행위자·조건 | 성공 결과 |
|---|---|---|---|---|---|
| FA-01 | 분석 계획 (내부) | Worker | 없음. `FileCreated`로 만든 Worker Job | 시스템 | 유형별 첫 실행과 `FileAnalysisPlanned` |
| FA-02 | 분석 실행 (내부) | Worker | 없음. `FileAnalysisPlanned`로 만든 Worker Job | 시스템 | 결과 기록과 파일 반영, 또는 실패 기록과 다음 실행 |
| FA-03 | 실행 복구 (내부) | Worker | 없음. 주기 Worker | 시스템 | 전달이 끊긴 실행 재전달, 멈춘 실행의 시간 초과, 계획이 빠진 파일의 재계획 |
| FA-04 | 스캔 중지 처리 (내부) | Worker | 없음. 스캔을 끈 설정 변경의 Worker Job | 시스템 | 끈 시각 전에 계획된 검사 취소와 파일 `SKIPPED` |
| FA-05 | 실패 분석 조회 | API | `GET M/file-analyses` | `FILES_REANALYZE` | 200, `items`, `nextCursor` |
| FA-06 | 분석 재시도 | API | `POST M/file-analyses/{analysisPublicId}/retry` | `FILES_REANALYZE`, 활성 Space·Mount, 끝난 최신 실행 | 202, 새 실행 |
| FA-07 | 실패 분석 조회 (관리자) | API | `GET /api/v2/admin/file-analyses` | `SYSTEM_ADMIN` | 200, `items`, `nextCursor` |
| FA-08 | 분석 재시도 (관리자) | API | `POST /api/v2/admin/file-analyses/{analysisPublicId}/retry` | `SYSTEM_ADMIN`, `reason`, 끝난 최신 실행 | 202, 새 실행 |

다른 문서가 정한 다음 단계는 이 문서의 유즈케이스가 자기 트랜잭션 안에서 부른다.

| 단계 | 정한 곳 | 부르는 곳 |
|---|---|---|
| FL-04 보안 검사 결과 반영 | [File](file-use-cases.md#보안-검사-결과-반영-fl-04) | FA-02의 `MALWARE_SCAN` 반영과 마지막 실패 |
| FL-05 재검사 시작 | [File](file-use-cases.md#재검사-시작-fl-05) | FA-06·08의 `MALWARE_SCAN` 재시도 |
| FL-08 스캔 중지 처리 | [File](file-use-cases.md#스캔-중지-처리-fl-08) | FA-04의 batch |
| TG-08 자동 태그 적용 | [Tag](tag-use-cases.md#자동-태그-적용-tg-08) | FA-02의 첫 `METADATA` 반영 |

분석 상세·이력 API는 두지 않는다. LLM 기반 AI 요약(`AI_METADATA`)과 사용자 정의 분석 pipeline은 v1 범위 밖이다. 구현은 [기획서 로드맵](../../.llm/%EB%B0%B1%EC%97%94%EB%93%9C%20%ED%94%84%EB%A1%9C%EB%8D%95%EC%85%98%20%EC%8B%A0%EA%B7%9C%20%EA%B5%AC%EC%B6%95%20%EA%B8%B0%ED%9A%8D%EC%84%9C.md#15-신규-개발-백로그)에 맞춘다. Outbox(P1-07)와 Upload finalize가 먼저 필요하고, Worker 실행 모드(P3-01) 위에 FA-01~04를 만든 뒤 유형별 실행을 metadata(P3-02)·Magika 판별(P3-09), 썸네일(P3-03), 파일 검사(P3-04)와 함께 연결한다. FA-05·06은 `FILES_REANALYZE` 권한과 함께, FA-07·08은 관리자 기능과 함께 만든다.

## 분석 계획 (FA-01)

```mermaid
flowchart LR
    A["Upload finalize<br/>FileCreated"] --> B["FA-01 계획"]
    B --> C["MALWARE_SCAN<br/>검사 상태 PENDING일 때"]
    B --> D["METADATA<br/>Magika 판별"]
    C --> E["FL-04<br/>판정 기록"]
    D --> F["결과 반영<br/>TG-08 자동 태그"]
    F --> G["THUMBNAIL<br/>IMAGE·VIDEO일 때 (기본값 1)"]
    G --> H["결과 반영<br/>thumbnailAvailable"]
```

1. **전달.** Upload finalize에서 `File.Create`가 남기는 `FileCreated` 이벤트를 `file-analysis` 그룹이 읽고 파일 PublicId로 FA-01을 실행한다. [이벤트 목록](../../contracts/events/README.md#이벤트-목록)
2. **대상.** 쓰기 트랜잭션 밖에서 Mount 범위 없이 파일과 Space 상태를 읽는다. 파일이 없거나 `PURGING`·`PURGED`이거나 Space가 `DELETING`·`DELETED`이면 아무것도 계획하지 않는다(기본값 11).
3. **유형.** 그 파일에 실행이 하나도 없는 유형만 계획하므로, 같은 이벤트가 다시 전달돼도 실행이 늘지 않는다.
   - `MALWARE_SCAN`: 검사 상태가 `PENDING`인 파일에 계획한다. 이때 스캔이 꺼져 있으면 계획하지 않고 `File.SkipScan`으로 `SKIPPED`로 바꾼다(기본값 12). 파일을 만든 뒤 계획하기 전에 스캔을 끄면 FL-08이 찾을 실행이 아직 없어 파일이 `PENDING`에 남기 때문이다. 이미 검사 실행이 있으면 스캔이 꺼져 있어도 건드리지 않는다. 끈 시각 전에 계획된 검사의 취소와 `SKIPPED` 전이는 FA-04가 맡는다.
   - `METADATA`: 모든 파일에 계획한다. 빈 파일도 실행하며, Magika가 `inode` 그룹을 돌려주므로 자동 태그는 붙지 않는다.
   - `THUMBNAIL`: 여기서 계획하지 않는다. `METADATA` 결과를 반영할 때 미리보기 종류를 보고 계획한다(기본값 1).
4. **생성.** 유형마다 `FileAnalysis.Create`에 파일·Space·Mount 내부 ID, 현재 schema version(v1), `IClock.UtcNow`, 순서 1, 실행기 이름·버전을 넘긴다. 생성한 실행마다 도메인이 `FileAnalysisPlanned`를 한 번 남기며, payload에는 실행 PublicId와 유형만 담는다.
5. **저장과 경합.** 새 실행이나 `SKIPPED` 전이가 있을 때만 쓰기 트랜잭션을 열어 함께 저장한다. 조회 뒤 삭제가 시작되어 실행이 생기는 경우는 허용한다. 이때 FA-02가 대상 상태를 다시 확인해 실행기를 호출하지 않는다. 같은 파일의 FA-01이 겹치면 순서 1의 유일성이 하나만 통과시킨다. 롤백한 쪽은 이미 계획된 유형을 확인해 중복 생성을 피한다. 이 확인은 처리기가 같은 호출에서 FA-01을 한 번 더 불러서 한다. `SkipScan`은 관찰한 파일 버전으로 저장한다. 처리 실패가 확정되면 [그룹별 격리 규칙](../adr/outbox-worker.md#장애별-동작)을 따른다.

## 분석 실행 (FA-02)

### 공통 흐름

1. **전달.** `FileAnalysisPlanned`의 [분석 유형별 담당 그룹](../adr/consumer-group-execution.md#분석-유형별-라우팅)이 기존 Job을 확인하거나 새로 등록한다. `MALWARE_SCAN`은 `malware-scan`, `METADATA`와 `THUMBNAIL`은 `metadata`가 실행 PublicId와 JobId, 분석 유형을 FA-02에 넘긴다. 같은 Job이 다시 오거나 다른 Job이 같은 실행을 가리켜도 2단계가 한 Job만 처리하게 한다. [WorkerJob 도메인](../../.llm/domains/worker-job.md)
2. **점유.** 점유 트랜잭션을 열기 전에 실행을 읽는다. 실행이 있고 저장된 분석 유형이 메시지와 다르면 점유 전에 `JOB_SCHEMA_UNSUPPORTED`로 해당 그룹에서 격리한다.
   - 실행이 없거나 이미 끝났으면(`COMPLETED`·`PARTIAL`·`FAILED`) 아무것도 바꾸지 않고 성공으로 끝낸다. 재전달된 Job이 결과를 두 번 반영하지 않는다.
   - `PROCESSING`이고 JobId가 같으면 앞선 전달이 처리 중에 멈춘 것이므로 3단계부터 이어서 처리한다. 시도 수는 오르지 않는다. JobId가 다르면 다른 Job이 처리 중이므로 끝낸다.
   - `PENDING`이면 쓰기 트랜잭션에서 3단계를 통과한 뒤 `Start(jobId, now)`로 `PROCESSING`으로 바꾸고 커밋한다. 실행 행은 관찰한 상태와 JobId를 원본 값으로 저장하므로(기본값 13), 그 사이 다른 Job이 먼저 점유했거나 FL-08이 취소했으면 충돌로 롤백한 뒤, 실행을 다시 읽어 그 상태로 끝낸다.
3. **대상 확인.** 새 점유는 트랜잭션 안에서, 같은 Job의 이어받기는 트랜잭션 밖에서 파일과 Space 상태를 읽는다. 파일이 `PURGING`·`PURGED`이거나 Space가 `DELETING`·`DELETED`이면 실행기를 부르지 않고, 쓰기 트랜잭션에서 실행을 `ANALYSIS_TARGET_UNAVAILABLE`로 끝낸다(`PENDING`이면 `Start` 뒤 `Fail`). 이 실패는 다시 시도하지 않고 파일을 바꾸지 않는다(기본값 11).
4. **실행.** 트랜잭션 밖에서 유형의 처리 포트를 부른다. 포트는 storage 참조로 원문을 열고, 유형마다 정한 시간 상한(Worker 설정) 안에서 끝낸다. 결과는 성공, 부분 성공(경고 코드), 원인을 분류한 실패 중 하나다. 파일 때문에 생긴 디코더 오류·크래시·시간 초과도 예외가 아니라 실패 결과로 돌려준다. 실행기 결과로 schema JSON을 만드는 일은 Core가 한다(기본값 5).
5. **기록과 반영.** 한 트랜잭션에서 실행을 다시 읽어 아직 `PROCESSING`이고 JobId가 같은지 확인한다. 아니면 다른 전달, FA-03의 시간 초과, FL-08의 취소 중 하나가 먼저 끝낸 것이므로 결과를 버린다. 썸네일은 그 실행이 `FAILED`로 끝나 있을 때만 만든 자산을 지운다. 같은 실행이 다른 전달로 이미 완료됐으면 같은 key를 쓰기 때문이다(기본값 9).
   - `METADATA`·`THUMBNAIL`의 성공·부분 성공 결과를 저장할 때는 [RP-39](../repositories/file-repositories.md#잠금과-트랜잭션)로 파일 항목과 Space를 잠근다. 잠금을 얻은 뒤 최신 상태를 읽고 아래의 유형별 규칙에 따라 완료 여부와 포인터 전진 여부를 정한다.
   - 완료할 수 있으면 성공은 `Complete(resultJson, now)`, 부분 성공은 `CompletePartial(resultJson, warningCode, now)`를 호출한다. 결과가 schema를 통과하지 못하면 `Fail(ANALYSIS_SCHEMA_INVALID)`로 끝내고 다시 시도하지 않는다.
   - 같은 트랜잭션에서 분석 이벤트(`FileAnalysisCompleted`·`FileAnalysisPartiallyCompleted`)와 반영이 만든 파일·태그·계획 이벤트를 Outbox에 기록한다. 실행 완료, 파일 갱신, 자동 태그, 악성 탐지 감사, Outbox는 함께 커밋되거나 함께 취소된다.
   - 저장이 충돌하면 롤백하고 같은 실행기 결과로 이 트랜잭션만 처음부터 다시 시도한다(Worker 설정 횟수, 기본값 14). 실행 행의 충돌과 파일·Tag 버전 충돌은 모두 `PRECONDITION_FAILED`로 올라와 구분하지 않는다. 자동 태그가 만드는 Tag나 연결이 동시 처리와 겹친 유일성 충돌(`TAG_NAME_CONFLICT`·`TAG_AUTO_TAG_KEY_CONFLICT`·`FILE_TAG_CONFLICT`)도 같은 충돌로 보고 다시 시도한다. 다시 읽은 실행이 더 이상 `PROCESSING`·같은 JobId가 아니면 결과를 버리고 같은 호출에서 성공으로 끝낸다. 호출 안에서 허용한 시도를 다 쓰면 마지막 충돌 오류를 반환한다. Worker는 처리 실패를 DLQ에 격리한다.
6. **실패.** 실행기가 실패하면 한 트랜잭션에서 실행을 다시 확인하고 `Fail(원인 코드, now)`와 `FileAnalysisFailed`를 기록한 뒤, [실패와 재시도](#실패와-재시도)대로 다음 실행을 만들거나 마지막 실패를 처리한다. 실패를 기록하면 유즈케이스는 성공으로 끝나며, 결과에 실행 상태와 이번 처리의 원래 원인을 담는다. Worker 호스트는 이를 구조화 로그와 지표로 남긴다.
7. **Job 확인.** 분석 결과와 필요한 후속 예약을 커밋하면 해당 그룹에서 ACK한다. 일시적인 인프라 장애에는 저장 상태를 확인하고 자동 복구한다. 처리 실패가 확정되면 즉시 DLQ에 저장하고 격리 완료를 기록한 뒤 ACK한다. [Outbox와 Worker 설계](../adr/outbox-worker.md#장애별-동작)

### 실패와 재시도

| 원인 코드 | 원인 | 다음 처리 |
|---|---|---|
| `ANALYSIS_PROVIDER_FAILED` | 실행기 오류·연결 실패 | 자동 재시도 |
| `ANALYSIS_TIMEOUT` | 실행 시간 상한 초과, FA-03이 찾은 멈춘 실행 | 자동 재시도 |
| `ANALYSIS_UNSUPPORTED` (기본값 11) | 손상됐거나 처리할 수 없는 내용, 생성기 한도 초과 | 마지막 실패 |
| `ANALYSIS_SCHEMA_INVALID` | 실행기 결과가 schema를 통과하지 못함 | 마지막 실패. Error 로그 |
| `FILE_STORAGE_MISSING` | 저장소 객체가 없음 | 마지막 실패. Error 로그 |
| `ANALYSIS_TARGET_UNAVAILABLE` (기본값 11) | 파일 영구 삭제 중·삭제됨, Space 삭제 중·삭제됨 | 끝. 파일을 바꾸지 않음 |
| `ANALYSIS_SCAN_DISABLED` | 스캔 중지로 취소 (FL-08) | 끝. 파일은 FL-08이 `SKIPPED`로 바꿈 |

- **자동 재시도(기본값 3).** 원인이 자동 재시도 대상이고 시도 수가 유형의 최대 시도 수(Worker 설정)보다 작으면, 시도 수에 따른 지수 backoff와 jitter로 `availableAt`을 먼저 계산한다. 실패를 기록하는 트랜잭션에서 `ScheduleRetry(now, availableAt)`로 다음 실행을 만든다. 새 실행이 남긴 `FileAnalysisPlanned` 한 건에 이 시각을 적용한다. 기다리는 동안에도 최신 실행이 `PENDING`이므로 미리보기와 검사 상태는 `PENDING`으로 보인다.
- **마지막 실패.** 자동 재시도를 하지 않는 실패는 그 실행에서 멈춘다. 재시도를 다 쓴 실패와, 시도 여유가 있어도 재시도하지 않는 원인(`ANALYSIS_UNSUPPORTED`·`ANALYSIS_SCHEMA_INVALID`·`FILE_STORAGE_MISSING`)의 실패가 여기에 해당한다. `MALWARE_SCAN`은 파일이 `PENDING`이면 FL-04로 `MarkScanFailed`를 호출하고 `FileScanFailed`를 기록한다. 기술적 실패는 접근을 막지 않는다. `METADATA`는 반영된 결과가 없으면 미리보기가 `FAILED`가 되고 자동 태그와 썸네일 계획도 없다. `THUMBNAIL`은 반영된 결과가 없으면 `thumbnailAvailable`이 false로 남는다. `ANALYSIS_TARGET_UNAVAILABLE`·`ANALYSIS_SCAN_DISABLED`는 이 처리를 하지 않는다.
- **로그와 경보.** 재시도를 다 쓴 실패와 `ANALYSIS_SCHEMA_INVALID`·`FILE_STORAGE_MISSING`은 Error 수준 구조화 로그와 지표로 남겨 경보에 걸리게 한다. `ANALYSIS_UNSUPPORTED`는 사용자 파일 때문에 흔히 생기므로 Information 수준이다. 원인을 고친 뒤 `FILES_REANALYZE`를 가진 사용자는 FA-05·06으로, 시스템 어드민은 FA-07·08로 찾아 다시 시도한다.
- `PARTIAL`은 쓸 수 있는 결과가 있는 실행이므로 자동 재시도하지 않는다(기본값 3). 시도 수나 순서를 더 올릴 수 없으면 도메인이 `ANALYSIS_RETRY_EXHAUSTED`를 돌려주며, 마지막 실패와 같이 처리한다. 이때도 실행의 원인 코드는 앞서 `Fail`로 기록한 원인을 유지한다.

### `MALWARE_SCAN`

- **실행.** 검사 포트(`IMalwareScanner`)가 원문 전체를 검사해 판정(`PASSED`·`MALICIOUS`)과 탐지 이름을 돌려준다. 검사기의 크기 한도나 암호화된 압축 파일 때문에 끝까지 검사하지 못했으면 부분 성공과 경고 코드 `ANALYSIS_SCAN_INCOMPLETE`로 돌려준다(기본값 4). 업로드 최대 크기(기본 10 GiB)가 검사기 한도보다 클 수 있다.
- **반영(FL-04).** 파일이 `PENDING`이고 `PURGED` 상태가 아니며 Space가 `DELETING`·`DELETED`가 아닐 때 아래 표대로 기록한다. 그 밖에는 실행만 끝낸다. 판정을 기록하면 파일 버전과 `updatedAt`이 오른다. 접근 제한은 FL-03이 현재 대응 단계로 계산한다.

| 실행 결과 | 파일 반영 | Outbox |
|---|---|---|
| `COMPLETED`, `PASSED` | `MarkScanPassed` | `FileScanPassed` |
| `COMPLETED`·`PARTIAL`, `MALICIOUS` | `MarkScanMalicious` | `FileMalwareDetected` |
| `PARTIAL`, `PASSED` (기본값 4) | `MarkScanFailed` | `FileScanFailed` |
| 마지막 실패 | `MarkScanFailed` | `FileScanFailed` |

- **악성 탐지 감사.** `COMPLETED`·`PARTIAL` 모두 파일이 실제로 `PENDING → MALICIOUS`로 바뀔 때만 [RP-107](../repositories/file-analysis-repositories.md#악성-탐지-감사-rp-107)로 시스템 감사 한 건을 등록한다. 결과를 버리거나 실행만 끝내면 감사도 없다. 감사 실패는 업무 트랜잭션을 롤백하고 운영 경보를 보낸다.
- 판정은 `METADATA`·`THUMBNAIL`의 실행과 반영을 막거나 기다리게 하지 않는다(기본값 1·8).

### `METADATA`

- **실행(기본값 5).** 판별 포트(`IMetadataExtractor`)가 Magika를 기본 예측 모드(high-confidence)로 실행해 세부 유형(label), 그룹(group), MIME, 점수를 돌려준다. Core는 이 값으로 미리보기 종류를 정해 결과를 만든다. 미리보기 종류 목록과 Magika 유형의 대응, HTML·SVG 같은 active content의 처리는 미리보기 설계에서 정하며, active content는 inline으로 여는 종류에 넣지 않는다.
- **반영.** `COMPLETED`·`PARTIAL`이면 `latest_metadata_analysis_id`를 이 실행으로 옮긴다. 지금 가리키는 결과의 순서가 더 크면 옮기지 않는다. 옮겼으면 같은 트랜잭션에서 다음을 한다.
  - 이전 포인터가 비어 있었으면, 즉 파일의 첫 `METADATA` 결과이면 TG-08로 그룹 자동 태그를 붙인다. 태그를 붙이면 파일 버전과 `updatedAt`이 오른다.
  - 미리보기 종류가 `IMAGE`·`VIDEO`이고 그 파일에 `THUMBNAIL` 실행이 하나도 없으면 `THUMBNAIL`을 순서 1로 계획하고 `FileAnalysisPlanned`를 기록한다(기본값 1).
- 반영할 때 파일이 `PURGING`·`PURGED`이거나 Space가 `DELETING`·`DELETED`이면, 결과는 `COMPLETED`·`PARTIAL`로 기록하되 포인터·자동 태그·`THUMBNAIL` 계획은 하지 않는다(기본값 17). 지울 자산이 없으므로 `THUMBNAIL`과 달리 실행을 실패로 바꾸지 않는다.
- 포인터를 옮겨도 파일 버전과 `updatedAt`은 그대로다. 미리보기는 파일 ETag에 들어가지 않는다. [File 상세의 ETag](file-use-cases.md#조회)
- `files.mime_type`은 바꾸지 않는다(기본값 6). Magika가 판별한 MIME은 결과에만 남는다.

### `THUMBNAIL`

- **미리보기 종류.** [RP-108](../repositories/file-analysis-repositories.md#반영된-메타데이터-rp-108)로 `files.latest_metadata_analysis_id`가 가리키는 반영된 `METADATA` 결과를 읽는다. 최신 실행이 대기·처리 중이거나 실패했어도 반영된 종류를 사용한다. 대상 확인 뒤에 읽은 결과가 없거나 종류가 `IMAGE`·`VIDEO`가 아니면 생성기를 부르지 않고 `ANALYSIS_UNSUPPORTED`로 끝낸다. 조회 자체가 실패하면 그 오류를 전파한다.
- **실행(기본값 9).** 썸네일 포트(`IThumbnailGenerator`)가 미리보기 종류(`IMAGE`·`VIDEO`)에 맞는 방식으로 작은 이미지를 만들어, 파일과 실행 PublicId로 정해지는 파일별 파생 자산 위치에 쓰고 key·형식·크기를 돌려준다. 같은 실행을 다시 처리하면 같은 key를 덮어쓴다. 디코더는 신뢰할 수 없는 원문을 읽으므로 시간·메모리·픽셀 수 한도 안에서 실행하고, 손상됐거나 한도를 넘는 원문은 `ANALYSIS_UNSUPPORTED`로 끝낸다.
- **반영.** `COMPLETED`·`PARTIAL`이면 `latest_thumbnail_analysis_id`를 순서가 더 클 때만 옮긴다. 파일 버전은 그대로다. 썸네일 endpoint는 반영된 결과의 자산을 읽고, 내보낼지는 FL-03(`THUMBNAIL`)과 `thumbnailAvailable`이 정한다. [미리보기·썸네일](file-use-cases.md#생성휴지통전송과의-경계)
- **반영하지 않는 자산.** 반영할 때 파일이 `PURGING`·`PURGED`이거나 Space가 `DELETING`·`DELETED`이면 실행을 `ANALYSIS_TARGET_UNAVAILABLE`로 끝내고, 커밋 뒤 만든 자산을 지운다. 지우지 못한 자산은 영구 삭제의 파생 자산 삭제나 reconciliation이 정리한다.
- 새 결과를 반영해도 이전 실행의 자산은 지우지 않고, 파일을 영구 삭제할 때 파일별 위치를 통째로 지운다(기본값 9).

### 결과 schema (v1)

| 유형 | 필수 (도메인 검증) | 선택 (기본값 5·9) |
|---|---|---|
| `MALWARE_SCAN` | `verdict`: `PASSED`·`MALICIOUS` | `signature`(탐지 이름) |
| `METADATA` | `magikaGroup`: 공백이 아닌 문자열. `previewKind`: 없음, null, 문자열 중 하나 | `magikaLabel`, `magikaMimeType`, `magikaScore`(0~1) |
| `THUMBNAIL` | `storageObjectKey`: 공백이 아닌 문자열 | `contentType`, `width`, `height`, `sizeBytes` |

결과는 중복 속성이 없는 JSON 객체다. 선택 속성은 v1 안에서 더하고, 필수 속성의 의미나 형식이 바뀌면 schema version을 올린다(기본값 7). 지금 도메인은 v1만 받는다. 결과는 일반 파일 응답에 그대로 나가지 않으며, 파일 응답에는 `FilePreviewPolicy`가 계산한 미리보기 상태·종류와 썸네일 유무만 나간다.

## 실행 복구 (FA-03)

FA-03은 파일 또는 실행 행을 잠그고 [담당 그룹의 전달 상태](../adr/consumer-group-execution.md#7-업무-복구의-전달-상태-조회)를 다시 확인한다. 계획 누락은 `FileCreated`의 `file-analysis` 그룹을, 전달 누락과 시간 초과는 `FileAnalysisPlanned`의 분석 유형에 따라 `malware-scan` 또는 `metadata` 그룹을 확인한다.

`None` 또는 `Succeeded`일 때만 아래 복구 규칙을 적용한다. 미발행·처리 중·격리 건은 건너뛴다. `Suspected`이면 v1에서는 원본을 보존하고 경보만 보낸다. 재전달·시간 초과 처리·재계획을 모두 건너뛴다. 격리 건은 [후속 수동 재시도](../decisions/follow-up-use-cases.md#dlq-수동-재시도) 대상으로 보존한다.

- **전달 누락.** `PENDING` 실행의 계획 시각에 최대 대기 시간과 유예를 더한 시각이 지나면 전달 이력을 확인한다. 위 조건을 충족하고 기존 전달로 진행할 수 없을 때만 공통 수집기에 새 EventId로 `FileAnalysisPlanned`를 등록한다. 기존 실행의 PublicId와 유형은 유지한다. 최대 대기 시간은 자동 재시도 backoff의 상한(jitter 포함)이고, 첫 실행과 재시도 요청은 0이다. 그래서 시도 수가 0인 실행(첫 실행·재시도 요청)과 1 이상인 실행(자동 재시도)에 서로 다른 기준을 적용하며, backoff를 기다리는 재시도는 건드리지 않는다. 다시 보낸 Job은 FA-02의 점유가 걸러 낸다.
- **멈춘 실행.** `PROCESSING` 실행 중, 시작 시각에 유형의 시간 상한과 유예를 더한 시각이 지난 실행을 `Fail(ANALYSIS_TIMEOUT)`으로 끝내고, 같은 트랜잭션에서 [재시도](#실패와-재시도) 규칙을 적용한다. 원래 처리가 늦게 끝나면 FA-02 5단계에서 결과를 버린다.
- **계획 누락(기본값 12).** 생성된 지 유예보다 오래됐는데 `METADATA` 실행이 하나도 없는 파일을 FA-01과 같은 계획 흐름(`FileAnalysisPlanningWorkflow`)으로 다시 계획한다. 실행이 없는 경우에도 `FileCreated`의 발행·처리 이력을 확인해 전달 중이거나 격리된 건은 제외한다. 최근 생성된 파일만 보며 `PURGING`·`PURGED` 파일과 `DELETING`·`DELETED` Space의 파일은 뺀다. FA-03은 RP-67로 파일을 잠근 트랜잭션에서 준비와 저장을 모두 수행한다.
- 실행이나 파일마다 따로 커밋한다. 가용성 장애로 하나를 기록하지 못하면 남은 후보를 처리하지 않고 실패를 반환하며, 다음 주기가 이어서 처리한다(기본값 19). 실행 주기, batch 크기, 유예, 계획 누락을 볼 기간은 Worker 설정이다.

## 스캔 중지 처리 (FA-04)

- 시스템 어드민이 스캔을 끄면 설정 변경과 같은 트랜잭션에 기록한 이벤트가 Worker Job이 되고, handler는 스캔을 끈 시각으로 FA-04를 실행한다. 설정 변경 유즈케이스와 끈 시각을 저장할 위치는 시스템 설정 설계에서 정한다. 이벤트는 [`MalwareScanDisabled`](../events/system-settings-events.md)다. [관리자 API의 바이러스 스캔](../../.llm/api/admin-internal.md#6-바이러스-스캔)
- 끈 시각이 `IClock.UtcNow`보다 늦으면(노드 사이 시계 차이) RP-44를 읽기 전에 `ANALYSIS_INVALID_STATE`를 반환한다. 시계 오차로 인한 일시적 인프라 장애가 확인되면 시각을 다시 확인한 뒤 복구하고, 입력 오류로 확정되면 DLQ에 격리한다(기본값 20). 도메인이 끈 시각 이전의 취소를 막기 때문이다.
  - 처리기는 차이가 5분 이하(제안)면 시계 오차로 본다. 메시지를 보류하고, 점유가 만료된 뒤 같은 끈 시각으로 다시 처리한다. 5분을 넘으면 입력 오류로 격리한다.
- FA-04는 FL-08을 batch마다 한 트랜잭션으로 반복한다. RP-44가 끈 시각보다 먼저 계획된 대기·진행 중 `MALWARE_SCAN` 실행과 파일을 계획 순서로 읽는다. 실행마다 `CancelMalwareScan(끈 시각, now)`으로 `FAILED`·`ANALYSIS_SCAN_DISABLED`를 만들고 `FileAnalysisFailed`를 기록하며, 파일이 `PENDING`이면 `File.SkipScan`으로 `SKIPPED`로 바꾼다. `PURGED` 파일은 바꾸지 않고 분석만 취소한다. 모든 batch에 처음 받은 시각을 넘기므로, 처리 중에 스캔을 다시 켜도 그 뒤에 계획된 검사는 건드리지 않는다.
- 읽은 실행이 batch 크기보다 적으면 끝낸다. 실행 상태나 파일 버전이 충돌하면 그 batch를 롤백하고 다시 읽는다. Job이 중간에 멈춰도 다시 전달되면 남은 실행부터 이어서 처리한다.
- 취소한 실행을 처리하던 Worker는 FA-02 5단계에서 결과를 버린다. 취소한 실행은 자동 재시도와 FA-06·08의 대상이 아니며, 파일이 `SKIPPED`이므로 FL-05의 재검사 대상도 아니다.

## 실패 조회와 재시도 (FA-05~08)

재시도를 다 쓴 실패와 내용 때문에 멈춘 실행은 그대로 남는다. 검사기 장애가 길었거나 실행기를 고친 뒤에는 실패를 찾아 다시 시도한다. Space 쪽에서는 `FILES_REANALYZE`를 가진 사용자가 Mount마다(FA-05·06), 운영 쪽에서는 시스템 어드민이 Space 구분 없이(FA-07·08) 처리한다(기본값 10·15). 실패한 휴지통 작업의 조회·재시작(TR-10·11)과 같은 모양이다. [Trash 관리자 조회와 재시작](trash-use-cases.md#관리자-조회와-재시작-tr-1011)

| 항목 | FA-05·06 | FA-07·08 |
|---|---|---|
| 경로 | `GET M/file-analyses`, `POST M/file-analyses/{analysisPublicId}/retry` | `GET /api/v2/admin/file-analyses`, `POST /api/v2/admin/file-analyses/{analysisPublicId}/retry` |
| 인가 | Mount 유효 `FILES_REANALYZE`. 부족하면 404 | `SYSTEM_ADMIN` Session. 아니면 403 |
| 범위 | 경로 Mount의 파일. 다른 Mount·Space의 실행은 404 | Space 구분 없음 |
| Space·Mount 상태 | 조회는 `ACTIVE`·`ARCHIVED`, 재시도는 `ACTIVE`. `DELETING`·`DELETED` Space는 404 | 보관 상태와 관계없이 허용. `DELETING`·`DELETED` Space의 재시도는 409 |
| 사유 | 받지 않음 | `reason` 필수 |
| 목록 항목 | 공통 필드 | 공통 필드와 `spacePublicId`·`mountPublicId`·`provider`·`modelVersion` |
| 감사 | 행위자를 담은 AuditEvent | 행위자와 사유를 담은 AuditEvent |

- **목록(FA-05·07).** 파일·유형의 최신 실행 중 `FAILED`·`PARTIAL`인 실행을 끝난 시각 내림차순으로, 끝난 시각이 같으면 PublicId 내림차순으로 정렬한 cursor 페이지다. `ANALYSIS_SCAN_DISABLED`·`ANALYSIS_TARGET_UNAVAILABLE` 실행, `PURGING`·`PURGED` 파일과 `DELETING`·`DELETED` Space의 실행은 뺀다. 휴지통의 파일은 포함한다. `analysisType`으로 거를 수 있고, `limit`은 기본 50, 1~100이다.
  - 다른 조회 유즈케이스처럼 트랜잭션 없이 읽고 Space·Mount 상태를 다시 확인하지 않는다. 인가 뒤 Space가 삭제 중이 되면 읽기 포트가 그 실행을 빼므로 빈 페이지가 된다. 적격 조건, 정렬, 위치 토큰 해석은 읽기 포트의 계약이다. [RP-104·105](../repositories/file-analysis-repositories.md#실패-목록-rp-104105)는 실패·부분 성공 후보보다 순서가 큰 실행이 없는지 모든 상태와 schema version에 걸쳐 확인한다. 공용 위치 토큰에 완료 시각과 실행 PublicId가 모두 있어야 한다. API가 요청자·경로·조회 조건에 묶어 서명한다.
  - 공통 필드는 `analysisPublicId`, `analysisType`, `status`, `errorCode`(`PARTIAL`이면 경고 코드), `attempt`, `executionSequence`, `filePublicId`, `fileName`, `createdAt`, `completedAt`이다. 실행기 이름·버전은 운영 정보이므로 관리자 목록에만 담는다(기본값 15).
- **재시도(FA-06·08).** [잠금과 조회부터 저장까지](../repositories/file-analysis-repositories.md#계획과-재시도의-트랜잭션) 한 쓰기 트랜잭션에서 처리한다. 잠금은 트랜잭션이 끝날 때까지 유지한다.
  1. FA-06은 인가된 Mount를 RP-29 공유 모드로 잠그고 소속을 확인한 뒤 그 Mount 범위에서 RP-95로 실행을 읽는다. FA-08은 Mount 잠금 없이 전체 범위에서 RP-95로 읽는다. 두 경로 모두 RP-39 `FindByIdForUpdateAsync`로 파일 항목과 Space를 잠근 뒤 최신 상태를 읽는다. 대상이 없거나 소속이 다르거나 파일이 `PURGING`·`PURGED`이면 404다. FA-06은 Space가 삭제 중이거나 삭제됐으면 404, Space·Mount가 보관됐으면 각각 409 `SPACE_ARCHIVED`·`MOUNT_ARCHIVED`다. FA-08은 Space가 `DELETING`·`DELETED`이면 409 `ANALYSIS_INVALID_STATE`를 반환한다.
  2. RP-97로 확인한 파일·유형의 최신 실행과 다르거나, `FAILED`·`PARTIAL`이 아니거나, 원인이 `ANALYSIS_SCAN_DISABLED`·`ANALYSIS_TARGET_UNAVAILABLE`이면 409 `ANALYSIS_INVALID_STATE`다. 재시도가 만든 다음 실행이 있으면 대상은 더 이상 최신이 아니므로, 같은 재시도를 다시 보내도 409다.
  3. `MALWARE_SCAN`은 FL-05를 따른다. 스캔이 꺼져 있으면 409 `ANALYSIS_SCAN_DISABLED`, 파일 검사 상태가 `FAILED`가 아니면 409 `FILE_INVALID_STATUS`다. 통과하면 `File.RequestRescan`으로 검사 상태를 `PENDING`으로 되돌리고 관찰한 파일 버전으로 저장한다. `MALICIOUS` 파일은 재검사하지 않고 격리 해제(FL-07)로 처리한다.
  4. `FileAnalysis.Create`로 다음 순서의 새 실행을 만든다. 자동 재시도와 달리 시도 수를 0부터 세며, 실행기 이름·버전은 현재 Worker 설정이다.
  5. 즉시 전달할 `FileAnalysisPlanned`와 [RP-106 감사](../repositories/file-analysis-repositories.md#재시도-감사-rp-106)를 함께 기록한다. 파일·Mount PublicId, 유형, 이전·새 실행 PublicId, Space 식별자와 행위자를 넘기고 발생 시각은 새 실행의 `CreatedAt`을 쓴다. FA-08만 사유를 남긴다. 감사 등록·저장 실패 시 모두 롤백하고 운영 경보를 보낸다. 성공 응답은 202와 새 실행의 목록 항목 형식이다.
  - `If-Match`와 `Idempotency-Key`는 받지 않고 상태로 경합을 막는다. 같은 실행을 동시에 재시도하면 한 요청만 성공한다. 잠금 뒤 최신 실행이 달라졌거나 다음 순서가 중복되면 409 `ANALYSIS_INVALID_STATE`다. 재검사의 파일 저장이 다른 쓰기와 충돌하면 새 트랜잭션에서 잠금과 조회부터 한 번 다시 처리하고, 또 충돌하면 409 `REQUEST_CONFLICT`다.
  - 휴지통의 파일도 다시 시도할 수 있다. FA-06은 Space·Mount가 `ACTIVE`여야 하고, FA-08은 보관된 Space·Mount의 파일도 다시 시도할 수 있다.
- **두지 않는 것.** 여러 실행의 일괄 재시도, 완료된 실행의 재분석, 끝나지 않은 실행의 취소는 두지 않는다(기본값 7·10).

## 동시성

- **점유.** 같은 실행을 가리키는 Job이 여럿이어도 실행 행을 관찰한 상태로 저장하므로 하나만 `PROCESSING`으로 바꾼다(기본값 13). 같은 Job의 재전달만 이어받는다. JobId 유일성(`ux_file_analyses_job_id`)은 한 Job이 두 실행을 점유하지 않게 한다.
- **끝내기 경합.** FA-02의 완료·실패, FA-03의 시간 초과, FA-04의 취소는 모두 관찰한 상태를 조건으로 저장하므로 먼저 커밋한 쪽만 반영된다. 늦은 완료는 결과를 버리고, 늦은 시간 초과·취소는 그 실행을 건너뛴다. Redis가 아직 살아 있는 consumer의 Job을 다른 consumer에 넘겨 같은 실행을 두 곳에서 처리해도, 같은 원문에서 같은 결과와 같은 썸네일 key가 나오므로 먼저 커밋한 쪽만 남는다.
- **같은 파일의 반영.** 한 파일의 `MALWARE_SCAN`·`METADATA`·`THUMBNAIL`은 따로 끝난다. 판정 기록과 자동 태그는 파일 버전으로 낙관적 동시성을 확인하고, 포인터는 `files` 행에서 순서가 더 클 때만 옮기므로 끝나는 순서와 관계없이 같은 결과가 된다. 같은 유형은 끝나지 않은 실행이 하나뿐이라 반영끼리 겹치지 않는다. 두 그룹이 같은 순간에 반영해도 교착되지 않도록 모든 경로가 `directory_entries`, `files` 순서로 행을 잠근다. [잠금 순서](../repositories/file-repositories.md#잠금과-트랜잭션)
- **파일의 다른 쓰기.** 이름 변경(FL-02), 태그 교체(TG-07), 격리 해제(FL-07), 휴지통 batch는 파일 버전을 올린다. 반영과 겹치면 반영 트랜잭션만 다시 시도하므로 양쪽이 모두 남는다(기본값 14). 반영이 먼저 커밋되면 그 전에 받은 ETag로 보낸 사용자 요청은 412다. [FL-04의 버전](file-use-cases.md#보안-검사-결과-반영-fl-04)
- **재시도 요청끼리.** 같은 파일에서 FA-06과 FA-08이 겹치면 파일 항목 잠금을 얻은 뒤의 최신 실행을 기준으로 판단한다. 뒤 요청은 새 순서를 확인해 409로 끝난다. 다른 등록 경로와 경합해도 파일·유형·실행 순서 유일성이 중복을 막는다.
- **자동 태그.** Tag 행 잠금과 자동 Tag 생성 경합은 [Tag 동시성](tag-use-cases.md#동시성)을 따른다.
- **영구 삭제.** PURGE 요청이 파일을 `PURGING`으로 바꾼 뒤 시작하는 실행은 실행기를 부르지 않는다. 이미 실행 중이던 `METADATA`·`THUMBNAIL`은 끝나도 반영하지 않고, 썸네일 자산을 지운다. PURGE의 파생 자산 삭제와 엇갈려 남은 자산은 reconciliation이 찾는다.
- **스캔 설정 변경.** 스캔 설정은 짧은 캐시를 거쳐 읽으므로, 끈 직후 캐시 TTL 동안 FA-01이 검사를 계획하거나 Upload finalize가 파일을 `PENDING`으로 만들 수 있다. 끈 시각 뒤에 계획된 검사는 도메인이 취소를 막으므로 그대로 실행되어 판정이 남는다. 스캔이 꺼진 동안 판정은 접근을 제한하지 않는다. [추가로 정할 항목](#추가로-정할-항목)

## 오류 계약

HTTP 응답은 FA-05~08에만 있다.

| 상황 | API 결과 |
|---|---|
| 잘못된 UUID, 허용하지 않는 `analysisType`, 범위 밖 `limit` | 400 `REQUEST_VALIDATION_FAILED` |
| FA-08의 `reason` 누락 | 400 `ADMIN_REASON_REQUIRED` |
| 위조됐거나 조회 조건과 맞지 않는 cursor | 400 `CURSOR_INVALID` |
| Session 인증 실패 | 401 공통 인증 오류 |
| FA-07·08에서 `SYSTEM_ADMIN` Session이 아님 | 403 |
| Space·Mount·실행 미존재, 다른 Mount·Space의 실행, `MOUNT_VIEW`·`FILES_READ`·`FILES_REANALYZE` 부족, `DELETING`·`DELETED` Space(FA-05·06), 파일 `PURGING`·`PURGED` | 404 `RESOURCE_NOT_FOUND` |
| FA-06에서 보관된 Space·Mount | 409 `SPACE_ARCHIVED`·`MOUNT_ARCHIVED` |
| 최신 실행이 아님, `FAILED`·`PARTIAL`이 아님, 다시 시도하지 않는 원인, FA-08의 `DELETING`·`DELETED` Space, 같은 재시도의 동시 요청 | 409 `ANALYSIS_INVALID_STATE` |
| `MALWARE_SCAN` 재시도인데 스캔이 꺼져 있음 | 409 `ANALYSIS_SCAN_DISABLED` |
| `MALWARE_SCAN` 재시도인데 파일 검사 상태가 `FAILED`가 아님 | 409 `FILE_INVALID_STATUS` |
| 재검사의 파일 저장이 다시 처리해도 충돌 | 409 `REQUEST_CONFLICT` |
| PostgreSQL 가용성 장애 | 503 `DEPENDENCY_UNAVAILABLE` |

FA-05·06의 필터 확인 순서는 [Folder 오류 계약](folder-use-cases.md#오류-계약)과 같다. FA-01~04에는 HTTP 응답이 없다. 결과를 기록한 실패는 유즈케이스 성공이고 Job을 ACK하며, 인프라 중단은 자동 복구하고 확정된 처리 실패는 즉시 격리한다. 실행의 원인 코드는 [실패와 재시도](#실패와-재시도) 표에 있으며, 그중 HTTP로도 나가는 것은 `ANALYSIS_SCAN_DISABLED`뿐이다.

## 다른 유즈케이스와의 경계

- **Upload.** finalize는 파일을 만들고 스캔 설정에 따라 검사 상태를 `PENDING`·`SKIPPED`로 정한 뒤 `FileCreated`를 기록한다. 분석 행은 만들지 않는다. 업로드 완료는 분석을 기다리지 않으며, 클라이언트는 파일 상세로 후처리 결과를 확인한다. [업로드 후처리](../../.llm/pipeline/upload.md#5단계--후처리)
- **File.** 상세·목록의 `preview`·`thumbnailAvailable`은 `FilePreviewPolicy`가 반영된 결과와 최신 `METADATA` 실행 상태로 계산하고, RP-38이 이 문서의 "최신 실행"과 "반영된 결과" 정의로 읽는다. 검사 판정의 표시와 접근 판정(FL-01·03), 탐지 파일의 관리자 조회와 격리 해제(FL-06·07)는 File 유즈케이스가 맡는다. 미리보기(`GET F/preview`)는 반영된 `METADATA` 결과의 미리보기 종류로, 썸네일(`GET F/thumbnail`)은 반영된 `THUMBNAIL` 결과의 자산으로 응답한다. [미리보기 상태](file-use-cases.md#목록-항목)
- **Tag.** TG-08의 Tag 찾기·생성, 파일당 상한, 잠금은 Tag 유즈케이스가 정한다. 이 문서는 TG-08을 부르는 조건(첫 `METADATA` 반영)과 트랜잭션만 정한다.
- **Trash.** 휴지통의 파일도 분석하고 반영하므로 복원하면 결과가 그대로다. PURGE는 저장소 객체와 함께 파일별 파생 자산 위치를 지워 모든 `THUMBNAIL` 실행의 자산을 정리한다(기본값 9). 분석 행은 TR-09가 최신 분석 참조를 null로 바꾼 뒤 파일 행보다 먼저 지운다. [PURGE](trash-use-cases.md#purge) · [영구 삭제 항목 정리](trash-use-cases.md#영구-삭제-항목-정리-tr-09)
- **보존.** 데이터베이스 보존 정책은 끝난 FileAnalysis를 "14일 또는 참조 File 삭제 시점 중 늦은 시점"에 지운다. 그래서 파일이 있는 동안에는 실행 이력을 지우지 않으며, TR-09가 파일과 함께 지운다. [삭제·보존 정책](../../.llm/database/README.md#삭제보존-정책)
- **Mount.** `FILES_REANALYZE`는 Mount 범위 권한이므로 Mount 덮어쓰기 목록·교체·권한 미리보기와 `myAccess.permissions`에 나온다. 그 규칙은 [Mount 유즈케이스](mount-use-cases.md)가 맡는다.
- **Share.** 공개 공유에는 썸네일이 없다. 공개 탐색의 미리보기 가용 값은 File 유즈케이스의 계산을 쓴다. [Share Link에 두지 않는 것](share-link-use-cases.md#v1에-두지-않는-것)
- **감사·알림·화면 갱신.** FL-04는 탐지 시 같은 트랜잭션에서 감사를 직접 저장한다. FA-06·08도 AuditEvent를 남긴다(기본값 10·15). `notification` 그룹은 파일에 반영된 탐지·검사 실패·해제를 알림으로 저장한다. 분석 종료 세 종류는 `file.analysis.changed`로 화면을 갱신한다. [소비자 그룹](../events/consumer-groups.md)
- **시스템 설정.** 스캔 사용 여부와 대응 단계, 스캔을 끈 시각과 그 이벤트는 시스템 설정 기능이 맡는다. 이 문서는 현재 값을 계획(FA-01)과 재검사 여부(FA-06·08)에만 쓴다.
- **Space 삭제.** Space 삭제 정리는 소속 파일의 분석 행과 썸네일 자산도 지운다. 진행 중인 실행과의 순서는 [Space 삭제 완료](../decisions/follow-up-use-cases.md#유즈케이스) 설계에서 정하며, 그때까지 FA-02는 `DELETING` Space의 실행을 시작하지 않는다(기본값 11).
- **Worker·Outbox.** 그룹별 Job 처리 이력(`worker_job_executions`), 인프라 복구, 첫 처리 실패의 DLQ 격리는 [Outbox와 Worker 설계](../adr/outbox-worker.md)를 따른다. 수동 재시도는 후속 기능이다. 분석의 다음 실행은 전달 가능 시각을 늦춘 Outbox 기록으로 예약한다(기본값 3).

## Core 구현 계약

| 유즈케이스 | 입력 | 결과 |
|---|---|---|
| `PlanFileAnalysesUseCase` (FA-01) | `PlanFileAnalysesCommand(FilePublicId)` | 계획한 유형, 이번 호출에서 검사를 건너뛰었는지(기본값 16) |
| `ExecuteFileAnalysisUseCase` (FA-02) | `ExecuteFileAnalysisCommand(AnalysisPublicId, JobId, AnalysisType)` | 실행 상태, 원인 코드, 다음 실행을 만들었는지, 이번 처리의 원래 원인 |
| `RecoverFileAnalysesUseCase` (FA-03) | `RecoverFileAnalysesCommand` | 다시 보낸 실행 수, 시간 초과로 끝낸 실행 수, 다시 계획한 파일 수 |
| `CancelPendingMalwareScansUseCase` (FA-04) | `CancelPendingMalwareScansCommand(DisabledAt)` | 취소한 검사 수 |
| `ListFailedFileAnalysesUseCase` (FA-05) | `ListFailedFileAnalysesQuery(Mount, AnalysisType?, Cursor, Limit)` | `FileAnalysisPageDto(Items, NextCursor)` |
| `RetryFileAnalysisUseCase` (FA-06) | `RetryFileAnalysisCommand(Mount, AnalysisPublicId)` | `FileAnalysisDto` |
| `ListAdminFailedFileAnalysesUseCase` (FA-07) | `ListAdminFailedFileAnalysesQuery(Admin, AnalysisType?, Cursor, Limit)` | `AdminFileAnalysisPageDto(Items, NextCursor)` |
| `RetryAdminFileAnalysisUseCase` (FA-08) | `RetryAdminFileAnalysisCommand(Admin, AnalysisPublicId, Reason)` | `AdminFileAnalysisDto` |

- 모두 `UseCases/FileAnalyses` 아래에 둔다. FA-01~04는 Worker 호스트의 handler가 부르며 API DI에 등록하지 않는다. FA-05~08은 `AddFileAnalysisServices`에서 `AddLoggedUseCase`로 등록한다. `Mount`는 `AuthorizedMountContext`, `Admin`은 `AuthorizedAdminContext`다. `.llm`의 `IFileAnalysisUseCases` 묶음 인터페이스(PlanForFile, Claim, Complete, Fail, Retry) 대신 유즈케이스별 `IUseCase<TInput, TOutput>` 계약을 따르며, Claim·Complete·Fail은 FA-02의 단계다.
- FA-02 결과의 상태는 처리할 실행이 없으면 null이고, 이미 끝났거나 다른 Job이 처리 중이면 저장된 상태다. 원인 코드는 실행에 기록된 코드이고, 이번 처리의 원래 원인은 이 호출이 실행을 `FAILED`로 끝냈을 때만 값이 있다.
- FA-06과 FA-08은 범위·상태 확인만 다르고 재시도 단계는 같으므로 공용 재시도 흐름을 함께 쓴다. `FileAnalysisDto`는 목록의 공통 필드를, `AdminFileAnalysisDto`는 여기에 Space·Mount PublicId와 실행기 이름·버전을 더한다.
- FL-04·05·08과 TG-08은 기존 골격대로 `internal` 단계로 두고, 부르는 유즈케이스의 트랜잭션에서 실행한다.
- Worker 설정(유형별 최대 시도 수와 시간 상한, backoff의 시작·상한·jitter, 반영 재시도 횟수, FA-03의 유예와 기간, batch 크기)은 TR-06처럼 생성자로 받는다.
- 실행기 결과로 schema JSON을 만드는 일, Magika 결과로 미리보기 종류를 정하는 일, TG-08이 만드는 Tag의 색상을 Magika 그룹으로 정하는 일, 재시도 여부와 대기 시간 계산은 Core 정책으로 둔다. 어댑터는 schema를 알지 못한다(기본값 5).

포트 이름은 구현할 때 조정할 수 있지만 책임은 다음과 같이 나눈다. 쓰기 포트를 트랜잭션 밖에서 호출하면 programmer error로 처리한다.

| 포트 | 책임 |
|---|---|
| `IFileAnalysisReader` | 실행 PublicId로 실행 snapshot을 읽는다(FA-06은 Mount 범위로). 파일·유형의 최신 실행과, 파일에 유형별 실행이 있는지 읽는다. 썸네일 생성에는 반영된 메타데이터만 읽는 `ReadAppliedMetadataAsync`를 쓴다. 테이블에 없는 Space ID는 Mount에서 함께 읽는다(기본값 13). |
| `IFileAnalysisWriter` | 새 실행을 등록하고 생성·종료 시 도메인이 남긴 이벤트를 수집한다. 상태 변경은 관찰한 상태와 JobId를 원본 값으로 등록해, 그 사이 바뀌었으면 저장할 때 충돌로 본다(기본값 13). |
| `IFileAnalysisResultPointerWriter` | `files.latest_metadata_analysis_id`·`latest_thumbnail_analysis_id`를 지정한 실행이 지금 가리키는 결과보다 순서가 클 때만 옮기고, 옮겼는지와 이전 포인터가 비어 있었는지를 돌려준다. 파일 버전과 다른 열은 바꾸지 않는다. [RP-68](../repositories/file-repositories.md#저장소-계약) |
| `IFileAnalysisMaintenanceReader` | FA-03을 위해 전달이 끊긴 `PENDING` 실행, 멈춘 `PROCESSING` 실행, `METADATA` 실행이 없는 최근 파일을 batch로 읽는다. |
| `IFailedFileAnalysisReader` | FA-05의 Mount 범위 페이지와 FA-07의 Space 구분 없는 페이지를 읽는다. |
| `IFileAnalysisAuditWriter` | 수동 재시도는 `RecordRetryAsync`, 악성 전이는 `RecordMalwareDetectionAsync`로 같은 트랜잭션에 등록한다. [감사 계약](../repositories/file-analysis-repositories.md#감사-등록-공통-규칙) |
| `IEventCollector` | FA-03에서 상태 변화 없이 기존 실행의 전달을 다시 요청할 때만 사용한다. 생성과 종료 이벤트는 저장 경로에서 수집한다. |
| `IFileAnalysisAutoTagReader` | TG-08이 붙일 Tag를 반영 트랜잭션에서 읽는다. 자동 태그 키로 상태와 관계없이 공유 잠금과 함께 읽고, 없으면 비교 이름이 같은 `ACTIVE` Tag를 행 잠금과 함께 읽는다. [Tag 포트](tag-use-cases.md#core-구현-계약) |
| `IMalwareScanner`·`IMetadataExtractor`·`IThumbnailGenerator` | `.llm`의 처리 포트다. storage 참조로 원문을 열어 실행하고, 성공·부분 성공·원인을 분류한 실패를 돌려준다. |

FA-06의 Mount 공유 잠금은 RP-29(`IContentTreeLock`)를 쓴다. 파일은 RP-39(`IFileAccessReader` 내부 ID, Space·Mount 상태 포함)로 읽고, FA-01의 Mount 범위 없는 PublicId 조회는 RP-42와 같은 조회다. 파일 변경은 RP-37(`IFileWriter`), 스캔 설정은 RP-40, FA-04의 대상은 RP-44를 쓴다. 자동 태그는 TG-08의 Tag 포트(`ITagWriter`·`IFileTagReader`·`IFileTagWriter`)와 색상 정책 `IFileAnalysisAutoTagColorSelector`를 쓰며, 공통 `IUnitOfWork`, `ITransactionExecutor`, `IClock`을 재사용한다. 자동 태그 생성과 파일 연결 이벤트는 [공통 수집 경로](../adr/outbox-worker.md#스냅샷과-예약-작업)로 저장한다. [File Repository](../repositories/file-repositories.md#저장소-계약)

## 선행 변경

코드와 스키마에 남은 변경이다.

- **도메인(반영함).** `FileAnalysis`의 상태 전이, 실행 순서와 시도 수, 스캔 중지 취소, 유형별 결과 schema v1 검증과 `ANALYSIS_INVALID_STATE`·`ANALYSIS_RETRY_EXHAUSTED`·`ANALYSIS_SCAN_DISABLED`·`ANALYSIS_SCHEMA_INVALID`를 추가했다. [도메인 코드](../../src/CloudSharp.Core/Domain/FileAnalyses/FileAnalysis.cs) · [결과 검증](../../src/CloudSharp.Core/Domain/FileAnalyses/FileAnalysisResultValidator.cs) · [도메인 테스트](../../tests/CloudSharp.Core.Tests/Domain/FileAnalyses/FileAnalysisTests.cs)
- **권한(기본값 15).** `SpacePermission`에 `FilesReanalyze`(코드 `FILES_REANALYZE`, 비트 16, 값 65536)를 더하고 다음을 함께 고친다.
  - Mount 범위 권한 집합, `FILES_READ`가 없을 때 함께 빼는 암묵 규칙, 덮어쓰기 요청의 허용 코드, `myAccess.permissions`와 권한 미리보기에 넣는다. `MountAuthorizationFilter`는 Mount 범위 권한만 요구 권한으로 받으므로 이 집합에 들어가야 FA-05·06에 쓸 수 있다.
  - ADMIN은 전체 권한 규칙으로 갖고 MEMBER·VIEWER 템플릿은 바꾸지 않는다. 그래서 기존 Role의 저장된 권한은 고치지 않는다.
  - Space Role 마스크 CHECK를 `131071`로, Mount 덮어쓰기 마스크 CHECK를 `122908`로 넓힌다.
  - 구현할 때 [Space와 Mount 권한](../security/permissions.md), [Mount API](../api/mount-api.md), [Memberships README](../../src/CloudSharp.Core/Domain/Memberships/README.md)의 권한 표와 예시를 갱신한다.
- **오류 코드.** `ANALYSIS_PROVIDER_FAILED`·`ANALYSIS_TIMEOUT`·`ANALYSIS_UNSUPPORTED`·`ANALYSIS_TARGET_UNAVAILABLE`과 경고 코드 `ANALYSIS_SCAN_INCOMPLETE`를 `ErrorCodes.FileAnalysis`에 더한다. 이들은 실행의 원인 코드로만 쓰므로 HTTP 카탈로그에 등록하지 않는다. `ANALYSIS_INVALID_STATE`·`ANALYSIS_SCAN_DISABLED`는 HTTP 카탈로그에 409로 등록하고, UnitOfWork는 `ux_file_analyses_execution` 위반을 `ANALYSIS_INVALID_STATE`로 바꾼다. `FILE_STORAGE_MISSING`은 File 유즈케이스의 선행 변경으로 더한다. [오류 카탈로그](../../src/CloudSharp.Api/Contracts/Mapping/ErrorHttpStatusCodeCatalog.cs)
- **처리 포트와 감사.** [처리 포트 다섯 개](../repositories/file-analysis-repositories.md#처리-포트)의 운영 구현을 등록하고 Worker 활성화 조건에 악성 탐지 감사를 추가한다.
- **영속성.** RP-95~103은 구현돼 있다. RP-104~108과 RP-38의 분석 projection을 구현하고 FA-06·08의 잠금·트랜잭션 경계를 변경한다. `ux_file_analyses_execution`은 현재 `schema_version`을 포함하므로 [세 열 유일 키](../../.llm/database/content.md#file_analyses)로 전환한다. [저장소 연동 작업](../repositories/file-analysis-repositories.md#남은-연동-작업)
- **Outbox.** 이벤트를 기록할 때 전달 가능 시각을 받을 수 있게 한다(기본값 3).
- **기반.** Outbox 기록·relay와 공용 Stream의 그룹별 소비(P1-07), Worker 실행 모드(P3-01), Upload finalize의 `FileCreated` 기록이 먼저 있어야 한다. 처리 어댑터는 P3-02·03·04·09에서 만든다.
- **설계 문서(반영함).** 이 문서의 결정을 다음 문서에 반영했다.
  - `.llm` 분석·파이프라인: [FileAnalysis 도메인](../../.llm/domains/file-analysis.md)(속성, 행위, 작업 순서, 재시도, 원인 코드, 동시성, Core 계약), [업로드 파이프라인](../../.llm/pipeline/upload.md#5단계--후처리)(후처리 그림과 표), [콘텐츠 테이블](../../.llm/database/content.md#file_analyses)(실행 순서와 포인터 규칙, 동시성, 실패 목록 인덱스).
  - `.llm` 권한·API: [권한 비트](../../.llm/database/README.md#권한-비트마스크)와 [Space Role 마스크](../../.llm/database/spaces-access.md)·[Mount 덮어쓰기](../../.llm/database/mounts.md)의 허용 비트, [Space Role 도메인](../../.llm/domains/space-role.md)·[Mount 도메인](../../.llm/domains/mount.md)·[인가 설계](../../.llm/auth/authorization.md)의 Mount 범위 권한, [Mount API](../../.llm/api/mounts.md)의 `myAccess`와 덮어쓰기 코드, [콘텐츠 API](../../.llm/api/content-transfer.md)와 [관리자 API](../../.llm/api/admin-internal.md)의 endpoint, [AuditEvent 도메인](../../.llm/domains/audit-event.md)의 대상, [기획서 7.2](../../.llm/%EB%B0%B1%EC%97%94%EB%93%9C%20%ED%94%84%EB%A1%9C%EB%8D%95%EC%85%98%20%EC%8B%A0%EA%B7%9C%20%EA%B5%AC%EC%B6%95%20%EA%B8%B0%ED%9A%8D%EC%84%9C.md#72-space-권한)의 권한 표.
  - 권한 계약: [권한 계약](../../contracts/permissions/README.md)의 Permission catalog, Mount 범위 권한, 콘텐츠 endpoint 표.
  - 유즈케이스·저장소: [File 유즈케이스](file-use-cases.md)의 FL-04·05·08과 분석 계획 경계, [Tag 유즈케이스](tag-use-cases.md)의 TG-08 충돌 처리와 해결한 추가로 정할 항목, [File Repository](../repositories/file-repositories.md)의 최신 실행 기준, [후속 유즈케이스](../decisions/follow-up-use-cases.md#후속이-아닌-항목)의 v1에서 뺀 대량 재분석.

## 분석 기본값

`.llm` 설계와 기존 유즈케이스 문서가 정하지 않았거나, 정한 내용과 다르게 정한 분석 동작이다. 모두 확정했다.

| # | 항목 | 결정 | 고르지 않은 대안 |
|---|---|---|---|
| 1 | 작업 순서와 `THUMBNAIL` 계획 | `MALWARE_SCAN`과 `METADATA`를 파일 생성 뒤 함께 계획하고 서로 기다리지 않는다. `THUMBNAIL`은 `METADATA` 결과를 반영할 때 미리보기 종류가 `IMAGE`·`VIDEO`이고 그 파일에 `THUMBNAIL` 실행이 없으면 계획한다. 검사 판정은 기다리지 않는다. Magika가 내용으로 판별한 파일만 썸네일을 만들고, 미리보기가 검사 시간만큼 늦지 않는다. | (a) 세 분석을 파일 생성 때 모두 계획한다(이전 업로드 그림). 썸네일을 만들 수 없는 대부분의 파일에도 실행이 생겨 실패로 남는다. 서버 MIME으로 걸러 계획하면 확장자로 정한 MIME이 틀릴 때 놓친다. (b) 검사를 먼저 끝내고 `METADATA`·`THUMBNAIL`을 계획한다. 탐지된 파일을 디코더에 넣지 않지만 모든 파일의 미리보기가 검사 시간만큼 늦고, 검사는 알려진 악성 코드만 잡으므로 디코더 보호는 어차피 한도와 격리가 맡아야 한다. |
| 2 | 실행 순서 | 파일·유형마다 schema version과 관계없이 1부터 이어 센다. 유일 키는 파일·유형·실행 순서다. 포인터는 순서가 더 큰 결과로만 옮긴다. | schema version마다 1부터 세면 최신 실행과 반영 대상을 고를 때 버전까지 비교해야 한다. |
| 3 | 자동 재시도 | `ANALYSIS_PROVIDER_FAILED`·`ANALYSIS_TIMEOUT`만 재시도한다. 실패를 기록하는 트랜잭션에서 `ScheduleRetry`로 다음 실행을 만들고, `FileAnalysisPlanned`의 전달 가능 시각을 지수 backoff와 jitter만큼 늦춘다. 시도 수는 사슬 전체에서 누적되고 유형별 최대 시도 수에서 멈춘다. `PARTIAL`과 내용 때문에 되풀이될 실패는 재시도하지 않는다. 기다리는 동안 최신 실행이 `PENDING`이라 미리보기와 검사 상태가 흔들리지 않는다. | (a) TR-08처럼 주기 Worker가 대기 시간이 지난 실패를 골라 다음 실행을 만든다. 기다리는 동안 최신 실행이 `FAILED`라 미리보기가 `FAILED`로 보였다가 `PENDING`으로 돌아간다. (b) 모든 실패와 `PARTIAL`을 재시도한다. 같은 원문에서 되풀이될 실패에 시도를 쓴다. |
| 4 | 검사의 부분 성공 | 크기 한도나 암호화로 끝까지 검사하지 못하면 `PARTIAL`과 `ANALYSIS_SCAN_INCOMPLETE`로 남긴다. 판정이 `MALICIOUS`면 악성으로, `PASSED`면 파일 검사 상태를 `FAILED`로 기록한다. `FAILED`는 접근을 막지 않으며, 한도를 고친 뒤 재검사할 수 있다. | (a) `PASSED`로 기록한다. 끝까지 검사하지 않은 파일이 통과로 보인다. (b) 검사에는 부분 성공을 쓰지 않고 실패로 보고한다. 자동 재시도가 같은 한도에 계속 걸리고, 원인이 경고 코드로 남지 않는다. |
| 5 | Magika 연동과 결과 | Worker 이미지에 버전을 고정한 공식 CLI를 넣고 파일마다 실행해 JSON 출력을 읽는다. v1 저장소가 Local FS이므로 파일 경로를 넘긴다. 어댑터는 판별 값만 돌려주고, Core가 미리보기 종류를 정해 schema JSON을 만든다. 결과에는 그룹·미리보기 종류에 더해 세부 유형·MIME·점수를 선택 속성으로 담는다. | (a) ONNX Runtime으로 Magika 모델을 .NET 안에서 실행한다. 프로세스 비용이 없지만 입력 전처리와 출력 해석을 모델 버전마다 공식 구현에 맞춰야 한다. (b) 별도 판별 서비스를 둔다. 컨테이너와 장애 지점이 늘어난다. |
| 6 | 서버 MIME | Magika 결과로 `files.mime_type`을 고치지 않는다. Magika의 MIME은 결과에만 남기고, 미리보기 종류와 자동 태그에만 쓴다. | Magika가 확신하면 `mimeType`을 고친다. 파일 버전이 올라 편집 중인 요청이 412가 되고, 다운로드 `Content-Type`이 업로드 뒤에 바뀐다. |
| 7 | 실행기·모델 변경 | 실행기 이름·버전은 계획할 때 Worker 설정에서 기록한다. 실행기나 Magika 모델이 바뀌어도 기존 파일을 다시 분석하지 않고 새 실행부터 새 버전을 쓴다. 선택 속성은 schema v1 안에서 더하고, 필수 속성이 바뀔 때만 version을 올린다. | 모델이 바뀌면 모든 파일의 `METADATA`를 다시 실행한다. 미리보기 종류만 바뀌고 자동 태그는 첫 결과 규칙 때문에 바뀌지 않으며, 파일 수만큼 Worker 부하가 생긴다. |
| 8 | 탐지 파일의 분석 | 검사 판정과 관계없이 `METADATA`·`THUMBNAIL`을 실행하고 반영하며, 자동 태그도 붙인다. 유형 태그는 형식만 드러내고, 미리보기·썸네일 노출은 FL-03이 대응 단계로 막는다. | 해제되지 않은 탐지 파일은 `METADATA`·`THUMBNAIL`을 건너뛴다. 검사보다 먼저 끝난 결과와 늦게 끝난 결과가 달라지고, 격리를 해제한 뒤 다시 계획해야 한다. |
| 9 | 썸네일 자산 | 생성기가 파일별 파생 자산 위치 아래에 실행 PublicId로 정해지는 key로 쓴다. 같은 실행을 다시 처리하면 덮어쓰고, 영구 삭제는 위치를 통째로 지워 이전 실행과 버린 실행의 자산까지 정리한다. 새 결과가 반영돼도 이전 자산은 남긴다. | 새 결과를 반영할 때 이전 자산을 지운다. 저장소를 덜 쓰지만 반영 트랜잭션 밖의 삭제와 그 실패 처리가 늘고, 이전 실행의 결과가 없는 자산을 가리킨다. |
| 10 | 관리자 조회·재시도 | TR-10·11처럼 `GET /api/v2/admin/file-analyses`와 `POST /api/v2/admin/file-analyses/{analysisPublicId}/retry`를 둔다(FA-07·08). 재시도는 끝난 최신 실행에만 허용하고, 새 실행을 만들어 시도 수를 0부터 센다. 사유를 AuditEvent로 남기고 202를 반환한다. `ANALYSIS_INVALID_STATE`·`ANALYSIS_SCAN_DISABLED`를 HTTP 카탈로그에 409로 등록한다. 기술적 실패 파일의 재검사(FL-05)는 이 재시도와 기본값 15의 재시도로 시작한다. | (a) 재시도 API 없이 자동 재시도와 로그·지표만 둔다. FL-05를 시작할 주체가 없어 기술적 실패 파일이 그대로 남는다. (b) 파일 단위 재분석 `POST /api/v2/admin/files/{filePublicId}/analyses`(본문에 유형) 하나만 둔다. `METADATA`·`THUMBNAIL` 실패를 찾을 목록이 없다. (c) 재시도도 `ScheduleRetry`로 시도 수를 이어받는다. 이미 소진한 사슬은 한 번 더 실패하면 바로 멈춘다. |
| 11 | 실행하지 않는 대상과 원인 코드 | 시작할 때 파일이 `PURGING`·`PURGED`이거나 Space가 `DELETING`·`DELETED`이면 실행기를 부르지 않고 `ANALYSIS_TARGET_UNAVAILABLE`로 끝낸다. 반영할 때도 이 상태의 `METADATA`·`THUMBNAIL`은 반영하지 않고, `DELETING` Space에서는 검사 판정도 기록하지 않는다. 손상됐거나 지원하지 않는 내용은 `ANALYSIS_UNSUPPORTED`로 남겨 재시도와 구분한다. | 상태와 관계없이 실행하고 반영만 거른다. 영구 삭제 중인 원문을 열다 저장소 오류로 실패·재시도한다. `.llm` 후보 코드만 쓰면 내용 때문인 실패도 `ANALYSIS_PROVIDER_FAILED`로 남아 재시도 여부를 코드로 가를 수 없다. |
| 12 | 계획 시점의 스캔 설정과 계획 누락 | FA-01은 `PENDING` 파일이라도 그때 스캔이 꺼져 있으면 검사를 계획하지 않고 `SKIPPED`로 바꾼다. FA-03은 `METADATA` 실행이 없는 최근 파일 중 전달 중이거나 격리된 건을 빼고 다시 계획한다. | (a) 파일 상태만 보고 검사를 계획한다. 끈 뒤에 계획된 검사는 FL-08이 취소하지 않으므로 스캔이 꺼진 동안에도 검사가 실행된다. (b) 계획 누락을 WorkerJob DLQ 수동 재처리에만 맡긴다. Redis에서 사라진 Job은 DLQ에도 없어 파일이 분석되지 않은 채 남는다. |
| 13 | 실행 행의 동시성과 Space ID | `file_analyses`에 열을 더하지 않는다. 상태 변경은 관찰한 `status`·`job_id`를 원본 값으로 저장하고, 도메인의 `SpaceId`는 복원할 때 Mount에서 읽는다. | `version`·`space_id` 열을 더한다. 다른 Aggregate와 같은 방식이지만 테이블 설계를 바꾼다. |
| 14 | 반영 충돌의 재시도 | 파일·Tag 버전 충돌이나 자동 태그의 Tag·연결 유일성 충돌로 반영이 롤백되면 같은 실행기 결과로 반영 트랜잭션만 다시 시도하고, 그래도 실패하면 DLQ에 격리한다. | FL-04·TG-08의 이전 문장대로 Job을 바로 다시 처리한다. 큰 파일의 검사와 판별을 처음부터 다시 한다. |
| 15 | 재분석 권한과 Mount의 실패 조회·재시도 | Mount 범위 권한 `FILES_REANALYZE`(비트 16)를 새로 두고, `GET M/file-analyses`와 `POST M/file-analyses/{analysisPublicId}/retry`로 그 Mount의 실패 조회와 재시도(재검사 포함)를 허용한다(FA-05·06). 가벼운 권한이 아니므로 기본 Role 중에는 ADMIN만 전체 권한 규칙으로 갖고 MEMBER·VIEWER에는 부여하지 않으며, 다른 Role·사용자에게는 Mount 덮어쓰기로 준다. `FILES_READ`가 없으면 무효이고 권한 부족은 404로 숨긴다. 조회는 보관 상태에서도, 재시도는 Space·Mount가 `ACTIVE`일 때만 허용한다. 사유는 받지 않고 행위자를 AuditEvent로 남긴다. 목록에는 실행기 이름·버전을 담지 않는다. Session 전용이다. | (a) Space 범위 권한으로 두고 `S/file-analyses`에서 Space 전체를 본다. v1에는 사용자 정의 Role이 없어 ADMIN 말고는 줄 방법이 없고, `PRIVATE` Mount의 파일 이름이 목록에 보인다. (b) 기존 권한을 쓴다. `FILES_WRITE`면 쓰기 권한이 있는 모든 멤버가 검사기 부하를 만들 수 있고, `MOUNT_MANAGE`면 Mount 설정 권한과 묶여 따로 줄 수 없다. (c) 시스템 어드민 경로(FA-07·08)만 둔다. Space 관리자가 자기 Space의 실패를 처리할 수 없다. |
| 16 | FA-01 결과의 검사 건너뜀 표시 | `MalwareScanSkipped`는 이번 호출에서 `SkipScan`으로 파일을 `SKIPPED`로 바꿨을 때만 true다. 이미 `SKIPPED`였던 파일은 false다. | 파일 검사 상태가 `SKIPPED`이면 true로 둔다. 업로드 때 정해진 상태와 이번 호출의 전이가 한 값에 섞인다. |
| 17 | 대상이 사라진 `METADATA` 결과 | 반영할 때 파일이 영구 삭제 중·삭제됐거나 Space가 삭제 중이면 결과를 `COMPLETED`·`PARTIAL`로 기록하고 반영만 하지 않는다. `MALWARE_SCAN`이 판정을 기록하지 않아도 실행은 끝내는 것과 같다. | `THUMBNAIL`처럼 `FAILED`·`ANALYSIS_TARGET_UNAVAILABLE`로 끝낸다. 지울 자산이 없는데 얻은 결과를 버린다. |
| 18 | `FileAnalysisFailed`를 남기는 경우 | 실행을 `FAILED`로 끝내는 모든 경우에 같은 트랜잭션으로 기록한다. 실행 실패, 시간 초과, 대상 없음, 스캔 중지 취소가 모두 포함된다. | 실행기가 실패했을 때만 기록한다. 시간 초과·취소로 끝난 실행이 이벤트에 남지 않아, 소비자가 실행이 끝났는지 알 수 없다. |
| 19 | FA-03의 가용성 장애 | 한 실행·파일을 기록하지 못하면 남은 후보를 처리하지 않고 `DEPENDENCY_UNAVAILABLE`을 반환한다. 앞서 커밋한 것은 남고, 다음 주기가 이어서 처리한다. | 남은 후보를 계속 처리한다. 데이터베이스 장애라면 같은 실패가 후보 수만큼 이어진다. |
| 20 | 현재 시각보다 늦은 스캔 끈 시각 | FA-04는 RP-44를 읽기 전에 `ANALYSIS_INVALID_STATE`를 반환한다. 확인된 시계 오차는 인프라 복구로 처리하고, 입력 오류는 DLQ에 격리한다. 도메인은 끈 시각 이전의 취소를 막는다. | Worker의 현재 시각으로 기준을 당겨 처리한다. 끈 시각 직전에 다른 노드가 계획한 검사를 놓칠 수 있다. |

## 추가로 정할 항목

- **Worker 설정.** 유형별 최대 시도 수와 시간 상한, backoff의 시작·상한·jitter, 반영 재시도 횟수, FA-03의 주기·유예·계획 누락 기간, FA-04의 batch 크기를 Worker 설계에서 정한다. 지금 코드의 [기본값](../../src/CloudSharp.Api/Workers/README.md#설정)은 어댑터를 붙여 시험하기 전의 값이다. `MALWARE_SCAN` 사슬을 다 쓰면 파일이 `FAILED`가 되어 재시도 요청이 필요하므로, 재시도 간격은 몇 시간짜리 검사기 장애를 넘길 수 있게 잡는다(기획서의 Worker 지연 허용은 24시간이다). 큰 파일 검사가 판별·썸네일을 막지 않도록 한 Worker에서 [그룹별로 한 건씩](../adr/consumer-group-execution.md#8-그룹별-설정) 동시에 실행한다.
- **검사기.** 검사 엔진과 연동 방식, 크기 한도, 부분 검사로 볼 경우와 경고 코드, 서명 DB 버전을 실행의 `ModelVersion`과 결과 중 어디에 남길지 P3-04에서 정한다.
- **미리보기 종류.** Magika 유형과 미리보기 종류의 대응표, active content 처리, 썸네일을 만드는 종류에 `PDF`를 더할지를 미리보기 설계에서 정한다.
- **썸네일 형식.** 형식, 크기, 비디오에서 고를 프레임, 생성기 라이브러리와 프로세스 격리 수준을 P3-03에서 정한다.
- **Local FS 밖의 저장소.** 원문을 로컬 경로로 열 수 없는 저장소(S3 등)를 쓰게 되면 Magika·검사기·생성기에 원문을 넘기는 방식(임시 파일, stream, 앞뒤 Range 읽기)을 정한다.
- **스캔을 끈 시각과 캐시.** 끈 시각을 저장할 위치와 FA-04를 시작하는 이벤트를 시스템 설정 설계에서 정한다. 캐시 TTL 동안 계획된 검사까지 취소하려면 기준 시각에 TTL을 더하거나 FA-01·finalize가 캐시 없이 읽어야 하며, 다시 켠 직후 계획된 검사와 겹치지 않게 함께 정한다.
- **분석 이전 파일.** FileAnalysis를 배포하기 전에 만든 파일에는 실행이 없다. 운영 데이터가 있으면 FA-03의 계획 누락 기간을 넓혀 한 번에 계획할지 정한다.
- **실패 목록 인덱스 도입 여부.** [저장소 기본값 3](../repositories/file-analysis-repositories.md#실패-목록-rp-104105)에 따라 기존 구성과 두 부분 인덱스 후보를 비교한다. 실패율, 누적 재시도 이력, 유형 필터 유무에 따른 읽기·쓰기 비용을 측정한 뒤 추가할 인덱스를 정한다.
- **Space 삭제와의 순서.** 진행 중인 실행과 Space 삭제 정리의 순서를 Space 삭제 완료 설계에서 정한다.

## 검증 기준

- **계획.** 같은 `FileCreated`를 두 번 처리해도 유형마다 실행이 하나다. `SKIPPED` 파일에는 `MALWARE_SCAN`이 없고, `PENDING` 파일은 계획할 때 스캔이 꺼져 있으면 `SKIPPED`가 되며 파일 버전이 오른다. 휴지통 파일과 보관된 Space·Mount의 파일도 계획하고, `PURGING` 파일과 `DELETING` Space의 파일은 계획하지 않는다. `THUMBNAIL`은 파일 생성 때 계획되지 않는다.
- **점유.** 같은 실행을 가리키는 두 Job 중 하나만 `PROCESSING`으로 바꾸고 시도 수는 1 오른다. 같은 Job이 다시 오면 이어서 처리하며 시도 수는 그대로다. 끝난 실행의 Job은 아무것도 바꾸지 않는다. `PURGING` 파일과 `DELETING` Space의 실행은 실행기를 부르지 않고 `ANALYSIS_TARGET_UNAVAILABLE`로 끝난다.
- **결과.** 유형별 v1 schema를 통과한 결과만 `COMPLETED`·`PARTIAL`이 되고, 통과하지 못하면 `ANALYSIS_SCHEMA_INVALID`로 끝나 재시도하지 않는다. 결과 기록, 파일 반영, 자동 태그, Outbox가 함께 커밋되며 하나가 실패하면 모두 롤백된다.
- **재시도.** 일시적 실패는 같은 트랜잭션에서 순서가 1 큰 실행을 만들고, 시도 수를 이어받으며, 전달이 backoff만큼 늦는다. 기다리는 동안 미리보기와 검사 상태는 `PENDING`이다. 최대 시도 수에 이르면 멈추고, `MALWARE_SCAN`이면 파일이 `FAILED`가 되어 `FileScanFailed`가 남는다. 시도 여유가 있어도 재시도하지 않는 원인으로 끝난 `MALWARE_SCAN`도 파일이 `FAILED`가 된다. `ANALYSIS_UNSUPPORTED`와 `PARTIAL`은 재시도하지 않는다. `ScheduleRetry`가 소진을 알려도 실행의 원인 코드는 처음 기록한 원인이다.
- **이벤트.** 실행을 `FAILED`로 끝내는 모든 경우(실행 실패, 시간 초과, 대상 없음, 스캔 중지 취소)에 `FileAnalysisFailed`가 같은 트랜잭션에 남는다. 대상이 사라진 `METADATA`는 `COMPLETED`·`PARTIAL`로 남고 반영되지 않는다.
- **반영.** 포인터는 순서가 더 큰 결과로만 옮겨지며, 파일 버전·`updatedAt`·ETag는 그대로다. 첫 `METADATA` 결과에서만 자동 태그가 붙고 파일 버전이 오른다. `IMAGE`·`VIDEO` 결과에서만 `THUMBNAIL`이 한 번 계획된다. 휴지통 파일에도 반영되어 복원 뒤에도 남는다. `PURGING` 파일에는 검사 판정만 기록되고 포인터·태그는 바뀌지 않는다. 재분석이 실패해도 반영된 결과와 미리보기는 그대로다. 반영된 종류가 `IMAGE`·`VIDEO`이면 최신 `METADATA`가 `PENDING`·`PROCESSING`·`FAILED`여도 썸네일을 생성한다.
- **검사.** `PASSED`·`MALICIOUS`·부분 검사가 표대로 기록되고 이벤트가 같은 트랜잭션에 남는다. 파일이 `PENDING`이 아니면 실행만 끝나고 파일은 그대로다. 이름 변경과 겹친 판정은 반영만 다시 시도해 둘 다 남는다. 악성 전이당 시스템 감사는 재시도 후에도 한 건이며 전이가 없으면 남지 않는다.
- **썸네일.** 같은 실행을 다시 처리하면 같은 key를 덮어쓰고, 다른 전달이 완료한 자산은 지우지 않는다. 시간 초과·취소로 버린 결과와 `PURGING` 파일의 결과는 자산을 지운다. 영구 삭제는 이전 실행의 자산까지 지운다. 손상된 이미지와 한도를 넘는 이미지는 `ANALYSIS_UNSUPPORTED`로 끝나고 원문 접근에 영향이 없다.
- **복구.** 복구 가능한 `PENDING` 실행은 다시 전달되고, backoff를 기다리는 재시도는 그동안 건드리지 않는다. 시간 상한을 넘긴 `PROCESSING` 실행은 `ANALYSIS_TIMEOUT`으로 끝나 다음 실행이 생기며, 늦게 끝난 원래 처리는 결과를 버린다. `METADATA` 실행이 없는 최근 파일은 다시 계획된다. 가용성 장애가 나면 남은 후보를 처리하지 않고 실패를 반환한다. 담당 그룹이 격리한 Job과 `Suspected` 건은 FA-03이 재전달·시간 초과 처리·재계획하지 않는다. `Suspected`는 경보만 발생하고 원본이 유지된다.
- **스캔 중지.** 끈 시각보다 먼저 계획된 대기·진행 중 검사만 `FAILED`·`ANALYSIS_SCAN_DISABLED`가 되고 파일은 `SKIPPED`가 된다. 처리 중에 다시 켠 뒤 계획된 검사는 그대로다. 취소된 검사가 늦게 끝나도 파일은 바뀌지 않는다. 취소된 실행은 자동 재시도와 재시도 요청의 대상이 아니다. `PURGED` 파일은 분석만 취소되고 그대로 남는다. 끈 시각이 현재 시각보다 늦으면 아무것도 읽지 않고 실패한다.
- **재분석 권한.** 기본 ADMIN과 Space 소유자는 모든 Mount에서 `FILES_REANALYZE`를 갖고, 기본 MEMBER·VIEWER는 갖지 않아 FA-05·06이 404다. Mount 덮어쓰기로 허용하면 그 Mount에서만 쓸 수 있고, `FILES_READ`를 거부하면 함께 무효다. 이 권한이 없는 사람은 덮어쓰기로 다른 사람에게 줄 수 없다. 보관된 Space·Mount에서 FA-05는 성공하고 FA-06은 409다. 다른 Mount의 실행 PublicId는 404이며 응답은 없는 실행과 같다. `PRIVATE` Mount의 실패는 그 Mount를 볼 수 없는 사람에게 보이지 않는다.
- **실패 조회·재시도.** FA-07·08은 `SYSTEM_ADMIN` Session이 아니면 403이다. 목록은 최신 실행 중 실패·부분 성공만 반환하고, 취소·대상 없음 실행과 영구 삭제 중인 파일은 뺀다. 끝난 시각이 같으면 PublicId 내림차순이며, 정렬과 cursor 경계에서 누락·중복이 없고, FA-05 항목에는 실행기 정보가 없다. 재시도는 최신이 아닌 실행, 끝나지 않은 실행, 취소된 실행에 409이고, 새 실행의 시도 수는 0이다. `MALWARE_SCAN` 재시도는 스캔이 꺼져 있거나 파일이 `FAILED`가 아니면 409이고, 성공하면 파일이 `PENDING`으로 돌아가 버전이 오른다. 두 경로 모두 AuditEvent가 남고 FA-08에는 사유가 담긴다. FA-06과 FA-08이 같은 실행을 동시에 다시 시도해도 하나만 성공한다.
- **재시도 경합과 감사.** 보관·삭제와 재시도의 커밋 순서를 바꿔 상태 재확인과 잠금 유지 여부를 확인한다. 감사 발생 시각은 새 실행 생성 시각과 같다. 재시도·탐지 감사 실패 시 부분 커밋이 없고 경보가 발생한다.
- **노출.** 일반 파일 응답에 실행기·원인 코드·탐지 이름이 없고, 로그·이벤트 payload에 파일 내용과 storage key가 없다. [기존 FileAnalysis 도메인 테스트](../../tests/CloudSharp.Core.Tests/Domain/FileAnalyses/FileAnalysisTests.cs)
