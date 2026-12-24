# CloudSharp 문서

## 프로젝트 개요

- [CloudSharp 프로젝트 종합 개요](project-overview.md) — 제품 목표, 범위, 현재 상태, 목표 아키텍처, 핵심 흐름, 운영 기준과 개발 로드맵

## 유즈케이스

- [Worker Job 유즈케이스](use-cases/worker-job-use-cases.md) — WK-01 실행 파이프라인과 WK-02~04 영속 알림 등록, 점유 갱신, 격리 완료
- [Auth 유즈케이스](use-cases/auth-use-cases.md) — 인증·내 계정 API, Session 수명주기와 구현 현황
- [Space 유즈케이스](use-cases/space-use-cases.md) — Space·Role·Membership·Invite의 API별 행위자, 상태, 결과와 구현 경계
- [Mount 유즈케이스](use-cases/mount-use-cases.md) — 목록·개설·설정·보관, Role·사용자별 권한과 미리보기, 후속 사용량 조회
- [Folder 유즈케이스](use-cases/folder-use-cases.md) — 상세, 생성, 이름 변경·이동, 100단계 깊이 상한, Mount 트리 잠금과 휴지통·업로드 경계
- [File 유즈케이스](use-cases/file-use-cases.md) — 상세, 이름 변경·이동, 목록 항목의 미리보기·태그, 접근 판정, 악성 대응 단계·재검사·관리자 격리 해제, 업로드·휴지통·다운로드 경계
- [Content 유즈케이스](use-cases/content-use-cases.md) — 파일·폴더 목록과 Mount·Space 범위의 파일·폴더 검색, 항목 계산과 검색 기본값
- [Tag 유즈케이스](use-cases/tag-use-cases.md) — 태그 정의 목록·생성·수정·삭제·병합, 파일 태그 전체 교체와 Magika 파일 유형 자동 태그, 잠금·경합, 태그 기본값과 Seafile 비교
- [Trash 유즈케이스](use-cases/trash-use-cases.md) — 휴지통 목록, 휴지통 이동·복원·영구 삭제 작업의 요청·조회와 Worker 처리, 보존 기간 만료 영구 삭제와 정리, 작업 겹침 규칙과 휴지통 기본값
- [FileAnalysis 유즈케이스](use-cases/file-analysis-use-cases.md) — 바이러스 검사·Magika 판별·썸네일의 계획과 Worker 실행, 자동 재시도와 멈춘 실행 복구, 스캔 중지 처리, `FILES_REANALYZE` 권한과 시스템 어드민의 실패 조회·재시도, 분석 기본값
- [Share Link 유즈케이스](use-cases/share-link-use-cases.md) — 공유 링크 목록·생성·상세·정책 변경·비활성화·다시 활성화·폐기, 공개 검증·탐색·다운로드 grant, 공유 grant 스트림 집계와 만료·영구 삭제 폐기·정리, 권한 상한·보관 상태·다운로드 한도 등 공유 기본값
- [후속 유즈케이스](decisions/follow-up-use-cases.md) — 계약을 정하고 구현을 미룬 유즈케이스·공통 기능의 착수 조건과 로드맵, v1에서 뺀 항목

## 구현된 API

- [Idempotency-Key 사용법](../src/CloudSharp.Api/README.md#idempotency-key) — 요청 재시도와 새 엔드포인트 등록
- [Auth API](api/auth-api.md) — 계정 등록, 로그인
- [User API](api/user-api.md) — 내 프로필 조회, 비밀번호 변경

## API 설계

- [Space API](api/space-api.md) — Space 목록·생성·상세·수정, 보관·재활성화·삭제, quota와 소유권 이전
- [Space Invite API](api/space-invite-api.md) — 초대 목록·생성·폐기·관리 상세, 공개 조회와 수락
- [Space Membership API](api/space-membership-api.md) — 멤버 목록·상세, Role 교체, 정지·활성화·제거와 본인 탈퇴
- [Space Role API](api/space-role-api.md) — 관리형 Role 목록과 유효 Permission
- [Mount API](api/mount-api.md) — Mount 조회·개설·설정·보관, 권한 덮어쓰기와 미리보기

## Core 테스트

- [Auth 테스트 케이스](tests/core/auth-test-cases.md) — User·Session 도메인 모델, Session 발급·인증, 등록·로그인·내 계정
- [Space 테스트 케이스](tests/core/space-test-cases.md) — Space 도메인 모델, 공통 인가 정책, SP-01~SP-10
- [Space Role 테스트 케이스](tests/core/space-role-test-cases.md) — 관리형 Role, Permission 코드, RL-01
- [Space Membership 테스트 케이스](tests/core/space-membership-test-cases.md) — Membership 상태와 Role 부여 이력, MB-01~MB-07
- [Space Invite 테스트 케이스](tests/core/space-invite-test-cases.md) — 초대 도메인 모델, IN-01~IN-05와 HTTP 검증 시나리오

## API 통합 테스트

- [Auth API 통합 테스트 케이스](tests/api-integration/auth-api-integration-test-cases.md) — 등록·로그인, 공통 HTTP 계약과 저장소 장애
- [User API 통합 테스트 케이스](tests/api-integration/user-api-integration-test-cases.md) — Session 인증, 프로필 조회, 비밀번호 변경

## Repository

- [Infrastructure Repository](repositories/persistence-repositories.md) — PostgreSQL의 공통 저장·트랜잭션 계약
- [Worker Job Repository](repositories/worker-job-repositories.md) — RP-58~67 실행 이력, 점유와 결과 확정, 업무 복구 전 전달 상태 조회
- [User Repository](repositories/user-repositories.md)
- [Space Repository](repositories/space-repositories.md)
- [Space Role Repository](repositories/space-role-repositories.md)
- [Space Membership Repository](repositories/space-membership-repositories.md)
- [Space Invite Repository](repositories/space-invite-repositories.md)
- [Mount Repository](repositories/mount-repositories.md) — Mount 저장·조회와 후속 전용 사용량 집계
- [Folder Repository](repositories/folder-repositories.md) — 콘텐츠 트리 잠금, 폴더 조회·조상 사슬·하위 높이, 이름 점유 확인과 폴더 변경 등록
- [File Repository](repositories/file-repositories.md) — 파일 조회·변경 등록, 분석·태그 일괄 조회, 접근 판정·스캔 설정 조회와 후속 Worker·관리자 조회
- [Content Repository](repositories/content-repositories.md) — 위치 목록·공개 탐색 목록·검색 조회, 유즈케이스별 포트 호출 순서와 재사용 포트, 정렬 인덱스·cursor 기본값
- [Tag Repository](repositories/tag-repositories.md) — Tag 목록·조회와 잠금 조회, 이름 확인, Tag·연결 변경과 일괄 제거·이동, 자동 태그 Tag 조회, 저장 오류 변환
- [File Analysis Repository](repositories/file-analysis-repositories.md) — FA-01~08의 포트와 트랜잭션, RP-95~108 실행·복구·실패 목록·재시도 및 악성 탐지 감사·반영된 메타데이터 조회, 처리 포트와 저장소 기본값
- [Share Link Repository](repositories/share-link-repositories.md) — SH-01~14가 요구하는 포트, RP-82~94 관리·공개 접근 조회와 변경·집계·정리, Redis grant 저장소, 포트가 없는 요구와 저장소 기본값
- [Trash Repository](repositories/trash-repositories.md) — RP-69~72 휴지통 작업 조회, 앞선 작업 대기, 하위 항목 batch 조회

## 도메인 이벤트

- [도메인 이벤트](events/README.md) — record 형태와 필드 순서, 기록 시점, 공개 계약과의 대응, 명시적 발행 제외와 확정한 기본값
- [File 이벤트](events/file-events.md) — 생성, 이름·부모 변경, 검사 판정, 악성 격리 해제, 태그 집합 변경
- [Folder 이벤트](events/folder-events.md) — 생성과 이름·부모 변경
- [Tag 이벤트](events/tag-events.md) — 생성, 이름·색상 변경, 삭제와 병합
- [ShareLink 이벤트](events/share-link-events.md) — 생성, 정책 변경, 비활성화·활성화·만료·폐기와 폐기 사유
- [TrashOperation 이벤트](events/trash-operation-events.md) — 작업 요청·완료·실패와 상태 변경 없는 재전달
- [FileAnalysis 이벤트](events/file-analysis-events.md) — 실행 계획과 전달 가능 시각, 완료·부분 완료·실패
- [Mount 이벤트](events/mount-events.md) — 개설, 설정 변경, 보관·재활성화, 권한 덮어쓰기 변경과 SSE 변경 신호
- [시스템 설정 이벤트](events/system-settings-events.md) — 스캔을 끈 시각으로 FA-04를 시작하는 `MalwareScanDisabled`
- [Space 접근과 초대 이벤트](events/space-access-events.md) — 역할·멤버십·Space 상태 변경과 초대 수락
- [소비자 그룹](events/consumer-groups.md) — 그룹별 담당 이벤트, 화면 신호와 전송 권한, Redis 재연결, 알림 수신자와 전송 주기, 감사 직접 저장과 주기 작업

## 설계·운영 문서

- [Transactional Outbox와 Worker 설계](adr/outbox-worker.md) — 도메인 이벤트 수집, UnitOfWork 적재, 공용 Stream, 인프라 복구, DLQ와 수동 재시도
- [소비자 그룹의 저장소·유즈케이스·정책 설계](adr/consumer-group-core-contracts.md) — [단일 Worker 설계](adr/consumer-group-execution.md)의 처리 흐름과 구현 순서
- [Worker Job 처리 정책](policies/worker-job-policies.md) — 담당 그룹, 중복·점유, 실패와 연기, 업무 복구 조건 (설계)
- [이벤트 목록과 메시지 계약](../contracts/events/README.md) — 발생 조건, 공개 필드, 버전 관리와 DLQ 예시
- [유즈케이스 로깅 데코레이터 설계](adr/use-case-logging-decorator.md) — 공통 실행 계약, 구조화 로그 정책, Transactional Outbox와의 책임 분리
- [아키텍처 결정 기록](adr/README.md)
- [제품·프로세스 결정 기록](decisions/README.md)
- [보안 문서](security/README.md)
- [Space와 Mount 권한](security/permissions.md) — Space 권한 코드와 기본 Role, Mount의 유효 권한 계산과 작업별 인가
- [출시 검증 문서](verification/README.md)
