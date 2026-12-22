# 후속 유즈케이스

## 결정

유즈케이스·API 문서에서 계약이나 방향을 정했지만 구현을 뒤로 미룬 유즈케이스와 공통 기능을 이 문서에 모은다. 계약은 원래 문서에 두고, 이 문서에는 미룬 범위와 착수 조건, 로드맵 위치만 적는다. 후속 항목을 구현하면 원래 문서의 현황을 고치고 이 문서에서 지운다. 2026-12-02에 `docs/use-cases`와 `docs/api`의 문서를 확인해 만들었다.

후속이 v1 이후라는 뜻은 아니다. 로그아웃, Space 삭제 완료, MCP 연결, 감사는 [v1 필수 범위](../project-overview.md#31-production-v1-필수-범위)에 들며 [기획서 백로그](../../.llm/%EB%B0%B1%EC%97%94%EB%93%9C%20%ED%94%84%EB%A1%9C%EB%8D%95%EC%85%98%20%EC%8B%A0%EA%B7%9C%20%EA%B5%AC%EC%B6%95%20%EA%B8%B0%ED%9A%8D%EC%84%9C.md#15-신규-개발-백로그)의 뒤 단계에서 구현한다. 내 프로필 수정과 Mount 사용량 조회는 API 설계에만 있고 필수 범위와 백로그에는 없다. v1 뒤로 미룬 것은 [여러 파일 태깅](#v1-뒤로-미룬-기능)뿐이다. 표의 로드맵 열은 백로그의 항목 ID와 우선순위다.

## 유즈케이스

`M`은 `/api/v2/spaces/{spacePublicId}/mounts/{mountPublicId}`다.

| 유즈케이스 | API | 미룬 범위와 착수 조건 | 로드맵 | 계약 |
|---|---|---|---|---|
| AU-03 현재 Session 로그아웃 | `DELETE /api/v2/auth/sessions/current` | 요청에 쓴 Session만 폐기하며, 폐기는 멱등이다. | P1-06 (P0) | [Auth 유즈케이스](../use-cases/auth-use-cases.md#1-등록과-session-관리) · [Session 설계](../../.llm/auth/session-token.md#61-현재-session-로그아웃) |
| AU-04 전체 로그아웃 | `DELETE /api/v2/auth/sessions` | 사용자 `securityVersion`을 올리고 모든 Session을 폐기한다. | P1-06 (P0) | [Auth 유즈케이스](../use-cases/auth-use-cases.md#1-등록과-session-관리) · [Session 설계](../../.llm/auth/session-token.md#62-전체-session-로그아웃) |
| US-02 내 프로필 수정 | `PATCH /api/v2/me` | User `If-Match`로 `displayName`만 바꾼다. 빈 PATCH는 400이다. | 없음 | [Auth 유즈케이스](../use-cases/auth-use-cases.md#2-내-계정) · [내 프로필 API](../../.llm/api/auth-users.md#4-내-프로필) |
| MT-11 Mount 사용량 조회 | `GET M/usage` | `MOUNT_VIEW`로 `PURGED`가 아닌 파일 크기의 합(`usedBytes`)을 반환한다. Content 구현 뒤, 파일 크기를 집계하는 RP-28 `IMountUsageReader`와 함께 구현한다. | 없음 | [Mount API](../api/mount-api.md#후속-사용량-조회) · [Mount Repository](../repositories/mount-repositories.md) |
| Space 삭제 완료 (내부) | 없음. `DELETING` Space를 찾는 주기 Worker. 이벤트와 소비자 그룹을 두지 않는다. [소비자 그룹](../events/consumer-groups.md#그룹이-아닌-작업) | `DELETING` Space의 종속 리소스를 정리하고, 사용량과 예약량이 모두 0이면 `DELETED`로 바꾼다. 두 값이 0이 되려면 파일 영구 삭제(P2-09)와 업로드 예약 정리(P2-05)가 있어야 한다. | P2-01 (P0) | [Space 유즈케이스](../use-cases/space-use-cases.md#1-space) · [SP-07](../api/space-api.md#sp-07-space-삭제-요청) · [Space 상태 전이](../../.llm/domains/space.md#상태-전이) |
| FL-07 격리 해제 (관리자) | `POST /api/v2/admin/files/{filePublicId}/malware-release` | Core와 API DI에 유즈케이스가 있다. [공통 Outbox 적재](../adr/outbox-worker.md#저장소별-수집-경로)로 `File.ReleaseMalware`의 이벤트를 수집한다. 필수 감사는 `IFileMalwareReleaseAuditWriter`에 연결한다. 저장소 연동 전에는 `DEPENDENCY_UNAVAILABLE`을 반환한다. | P3-04 (P0) | [File 유즈케이스](../use-cases/file-use-cases.md#관리자-조회와-격리-해제-fl-06fl-07) |

## 공통 기능

### MCP 연결

지금은 MCP credential을 받는 경로가 없다. MCP credential 발급과 인증 handler, scope 검사(P3-07, P0)를 만든 뒤 아래 작업에 MCP를 연결하고, 그 위에 MCP 도구(P3-08, P1)를 만든다. 계정·Session API는 MCP를 허용하지 않는다. [MCP scope](../../.llm/api/notifications-mcp.md#6-mcp-scope) · [MCP 인증](../../.llm/auth/authentication.md#5-mcp-authenticationhandler) · [MCP 인가](../../.llm/auth/authorization.md#6-mcp-actor의-space-평가)

| 영역 | MCP에 허용할 작업 | 원래 문서 |
|---|---|---|
| Space | SP-01 목록, SP-03 상세, SP-08 quota. 상세와 quota에는 `spaces:read`가 필요하다. 결과와 유효 권한은 credential의 Space allowlist와 scope, 발급자의 현재 권한으로 계산하고, cursor의 요청자 범위에 credential을 넣는다. | [Space 유즈케이스](../use-cases/space-use-cases.md#공통-계약) · [Space API](../api/space-api.md#공통-계약) |
| Content | CT-01·02 목록(`files:read`), CT-03·04 검색(`search:read`) | [Content 유즈케이스](../use-cases/content-use-cases.md#공통-규칙) |
| Folder | `files:read`·`files:write` | [Folder 유즈케이스](../use-cases/folder-use-cases.md#공통-규칙) |
| File | `files:read`·`files:write`. 원문 미리보기에는 `metadata:read`가 아니라 `files:read`가 필요하다. | [File 유즈케이스](../use-cases/file-use-cases.md#공통-규칙) · [미리보기 scope](../use-cases/file-use-cases.md#선행-변경) |
| Tag | TG-01 목록(`metadata:read`), TG-07 파일 태그 교체(`files:write`). 나머지 태그 정의 작업은 Session 전용이다. | [Tag 유즈케이스](../use-cases/tag-use-cases.md#공통-규칙) |

MCP 검색 호출을 AuditEvent로 남길지는 아직 정하지 않았다. [Content의 추가로 정할 항목](../use-cases/content-use-cases.md#추가로-정할-항목)

### DLQ 수동 재시도

P1-07에서 공용 이벤트 Stream과 그룹별 처리 이력, 처리 실패의 즉시 DLQ 격리를 구현했다. 운영 경보 연결과 실패 조회·수동 재시도는 [Outbox 후속 백로그](outbox-backlog.md)에서 관리한다. [Outbox와 Worker 설계](../adr/outbox-worker.md#dlq-기록과-수동-재시도)

- 권한이 있는 운영자가 실패 ID와 사유를 지정한다. 해당 그룹의 미해결 실패만 한 번 점유하고 기존 JobId로 실행한다. 다른 그룹에는 전달하지 않는다.
- 성공·진행 중·이미 대체된 실패에 대한 중복 요청은 실행하지 않는다. 요청자와 사유, 이전 실패 ID와 처리 결과를 감사에 남긴다.
- 휴지통 작업 재시작과 파일 재분석은 각각의 업무 API에서 처리한다. DLQ 운영 권한과 API 경로는 후속 설계에서 정한다.

### 전역 관리자 우회와 영속 감사

- 구현된 Space·Mount·Invite·Membership API는 `SYSTEM_ADMIN`도 실제 OWNER·Membership으로 평가하고 전역 우회를 쓰지 않는다. 우회는 그 요청의 영속 감사 경로를 연결한 endpoint부터 켠다. [관리자 우회 감사](api-admin-bypass-audit.md)
- Space 변경의 감사와, Invite·Membership 변경의 영속 감사도 함께 미뤘다. Membership은 실제 Role 변경을 감사한다. 업무 변경의 Outbox 적재는 구현했다. 감사 저장은 별도로 연결한다.
- 로드맵은 Outbox가 P1-07 (P0), AuditEvent가 P3-10 (P1)이다.

[Space API](../api/space-api.md#현재-구현과-후속-계약) · [Mount API](../api/mount-api.md#공통-계약) · [Space Invite API](../api/space-invite-api.md#공통-계약) · [Space Membership API](../api/space-membership-api.md#엔드포인트-구현-시-연결할-계약)

### 인증 요청 제한과 Session 활동 갱신

- **인증 요청 제한.** 로그인할 때 IP와 정규화한 login ID 조합으로 요청 수를 제한해 brute force를 막는다. [로그인 설계](../../.llm/auth/session-token.md#5-로그인)
- **Session 활동 갱신.** 지금은 인증할 때 `LastSeenAt`과 유휴 만료 시각을 바꾸지 않으므로, 계속 사용해도 Session이 발급 24시간 뒤에 만료된다. 설계는 마지막 갱신에서 5분 이상 지난 요청마다 `lastSeenAt`과 유휴 만료(24시간 뒤, 절대 만료 이내)를 원자적으로 갱신하는 것이다. 갱신이 실패하면 요청을 거부하는 것이 기본값이며, 운영 정책은 ADR로 정한다. [만료 정책](../../.llm/auth/session-token.md#4-만료-정책) · [장애와 복구](../../.llm/auth/session-token.md#10-장애와-복구)
- 로드맵은 둘 다 P1-06 (P0)이다. MCP 인증은 [MCP 연결](#mcp-연결)에서 다룬다. [Auth 후속 구현](../use-cases/auth-use-cases.md#후속-구현)

### 파일 분석과 태그 표시

RP-38 `IFileAnnotationReader`는 모든 파일에 빈 결과를 반환한다. 그래서 이 포트를 쓰는 FL-01·02·06·07, CT-01~04, SH-08~10, TG-07의 파일 응답은 미리보기가 `PENDING`, `thumbnailAvailable`이 false, 태그가 빈 목록이다. 분석된 파일도 태그도 없는 지금 상태와 같은 값이어서, 이 값으로 FL-01·02를 먼저 연결했다. [File Repository](../repositories/file-repositories.md#조회)

- **분석.** `IFileAnalysisWriter`가 `file_analyses`에 실행을 저장하고 계획·종료 이벤트를 수집하며, `IFileAnalysisResultPointerWriter`(RP-68)가 `files.latest_*_analysis_id`를 옮긴다. 분석 Worker의 처리기와 복구도 연결했다. 남은 것은 검사기·Magika·썸네일 어댑터, 미리보기 종류와 자동 태그 색상 정책, RP-38의 분석 projection이다. 앞의 다섯 포트가 모두 등록되면 [분석 그룹이 열린다](../adr/consumer-group-execution.md#활성화-조건). 로드맵은 P3-02·P3-03 (P1)과 P3-04 (P0)이다. [FileAnalysis 공통 규칙](../use-cases/file-analysis-use-cases.md#공통-규칙)
- **태그.** `tags`·`file_tags`의 EF 매핑은 완료했다. Tag 저장소는 모든 메서드가 `NotImplementedException`이고 DI에 등록되지 않았다. RP-38의 태그 projection은 늦어도 태그 교체(TG-07)와 자동 태그(TG-08)를 연결할 때 함께 구현한다. TG-07은 연결을 저장한 뒤 RP-38로 응답의 태그를 읽으므로, 빈 결과가 남아 있으면 저장한 태그가 응답과 FL-01에 나오지 않는다. 로드맵은 P2-08 (P1)이다. [Tag 테이블](../../.llm/database/content.md#tags) · [TG-07의 조회](../repositories/file-repositories.md#잠금과-트랜잭션)

### 바이러스 스캔 설정

RP-40 `IMalwareScanPolicyReader`는 저장소를 읽지 않고 설치 직후 값인 `MalwareScanPolicy.Default`(스캔 꺼짐, `WARN`)를 반환한다. 그래서 모든 파일의 `accessStatus`가 `AVAILABLE`이고, 원문 접근 정책(FL-03)은 탐지 파일을 제한하지 않는다. [File Repository](../repositories/file-repositories.md#조회)

- **착수 조건.** 스캔 사용 여부와 대응 단계는 시스템 설정이 소유하지만, 시스템 설정 설계가 없다. 설정을 둘 곳과 캐시 TTL, 변경 endpoint, FL-08에 넘길 스캔을 끈 시각의 기록 위치를 이 설계에서 정한 뒤 구현한다. [바이러스 스캔 정책](virus-scan-policy.md#설정-주체) · [File Repository의 정할 것](../repositories/file-repositories.md#정할-것) · [관리자 API](../../.llm/api/admin-internal.md#6-바이러스-스캔)
- **착수 순서.** 늦어도 설정 변경 endpoint와 함께 구현한다. endpoint가 먼저 생기면 RP-40이 바뀐 값을 무시하므로, 단계를 바꾸면 이미 탐지된 파일에도 바로 적용한다는 정책을 지키지 못한다. 또 스캐너 adapter 없이 스캔을 켜면 분석 그룹이 열리지 않아 새 파일은 검사되지 않은 채 `PENDING`에 남는다.
- 로드맵은 P3-04 (P0)다. 시스템 설정 저장소는 백로그에 별도 항목이 없다.

## v1 뒤로 미룬 기능

- **여러 파일 태깅.** 한 Mount 안의 여러 파일에 같은 태그를 더하거나 빼는 연산이다. API 설계가 태그 추가·제거 endpoint를 전체 교체(TG-07)로 합친 결정을 일부 되돌리므로, 도입할 때 API 설계와 함께 정한다. [Tag 후속 기능](../use-cases/tag-use-cases.md#후속-기능)

## 후속이 아닌 항목

- **v1에서 뺀 기능.** 미룬 것이 아니라 v1 범위에서 뺐다. 다시 넣으려면 설계부터 바꾼다.
  - 태그 계층, 태그별 파일 수, 태그 가져오기·내보내기와 일괄 생성·삭제, Mount별 태그 켜기·끄기. [Seafile 비교](../use-cases/tag-use-cases.md#seafile-비교)
  - LLM 기반 AI 요약·태그(`AI_METADATA`). [Tag 공통 규칙](../use-cases/tag-use-cases.md#공통-규칙)
  - 사용자명 로그인, 이메일·사용자명 변경. [로그인 API](../../.llm/api/auth-users.md#3-로그인과-로그아웃) · [내 프로필 API](../../.llm/api/auth-users.md#4-내-프로필)
  - 사용자 정의 Role. [Space Role 설계](../../.llm/domains/space-role.md#목적과-책임)
  - 파일 복사와 버전 관리. [File 유즈케이스](../use-cases/file-use-cases.md#유즈케이스-목록) · [v1 제외 범위](../project-overview.md#32-production-v1-제외-범위)
  - TrashOperation 취소. 휴지통 이동은 끝난 뒤 복원으로, 복원은 끝난 뒤 휴지통 이동으로 되돌리며 영구 삭제는 되돌리지 않는다. [Trash 기본값](../use-cases/trash-use-cases.md#휴지통-기본값)
  - 비동기 작업 목록. Upload와 TrashOperation은 생성 응답의 PublicId로만 조회한다. 필요해지면 두 작업을 함께 설계한다. [Trash 기본값](../use-cases/trash-use-cases.md#휴지통-기본값)
  - 공유 링크 token의 다시 보기·재발급, Mount 최상위 전체 공유, 공개 썸네일과 폴더 묶음(ZIP) 다운로드, 링크별 IP 제한·방문자 확인·접근 알림. [Share Link에 두지 않는 것](../use-cases/share-link-use-cases.md#v1에-두지-않는-것)
  - 파일 분석의 일괄 재시도와 완료된 실행의 재분석(검사기 장애 뒤의 일괄 재검사, Magika 모델 변경 뒤의 재판별), 진행 중인 실행의 취소. 실패한 실행은 하나씩 다시 시도한다. [FileAnalysis 기본값](../use-cases/file-analysis-use-cases.md#분석-기본값)
- **아직 정하지 않은 동작.** 각 문서의 "추가로 정할 항목"에 있다. [Tag](../use-cases/tag-use-cases.md#추가로-정할-항목) · [Folder](../use-cases/folder-use-cases.md#추가로-정할-항목) · [Content](../use-cases/content-use-cases.md#추가로-정할-항목) · [Trash](../use-cases/trash-use-cases.md#추가로-정할-항목) · [Space](../use-cases/space-use-cases.md#api-계약에서-추가로-정할-항목) · [Share Link](../use-cases/share-link-use-cases.md#추가로-정할-항목) · [FileAnalysis](../use-cases/file-analysis-use-cases.md#추가로-정할-항목)
- **유즈케이스 문서가 없는 v1 영역.** 업로드, 다운로드, 알림, 관리자 기능은 문서가 아직 없을 뿐 로드맵의 v1 작업이다. 다른 문서가 이 영역으로 넘긴 결정은 해당 유즈케이스를 설계할 때 정한다.
