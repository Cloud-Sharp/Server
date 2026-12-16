# 관리자 우회 감사

## 결정

관리자 우회는 해당 요청의 영속 감사 경로가 연결된 엔드포인트에서 활성화한다. [인가 감사 계약](../../.llm/auth/authorization.md#11-auditevent)

## 관리자 우회 감사

- 실제로 `SYSTEM_ADMIN_BYPASS`를 사용한 요청마다 행위자와 대상 리소스의 PublicId, 작업, 결과, correlation ID를 기록한다. 대상이 삭제된 뒤에도 식별할 수 있도록 스냅샷을 보관한다. 토큰과 해시, 비밀번호, `Authorization` 헤더, 파일 내용은 기록 대상에서 제외한다. [AuditEvent 설계](../../.llm/domains/audit-event.md)
- 우회로 민감한 변경을 수행할 때는 업무 변경과 감사 이벤트를 같은 트랜잭션에 저장한다. 감사 이벤트를 저장할 수 없으면 변경을 롤백한다. 우회로 조회한 경우에는 보호된 데이터를 반환하기 전에 감사 이벤트를 영속화한다. 감사 기록은 업무 트랜잭션에서 `audit_events`에 직접 추가한다. [감사 실패 처리](../../.llm/auth/security-testing.md#4-장애-처리) · [감사 저장소 계약](../../.llm/database/integration-operations.md#audit_events)

## 저장 방식

감사는 Outbox와 소비자 그룹을 거치지 않는다. 업무 변경과 같은 트랜잭션에서 `audit_events`에 직접 추가하므로 함께 커밋되거나 함께 롤백된다. 2026-12-16에 Outbox를 거친 감사 그룹의 투영에서 이 방식으로 바꿨다. 감사 기록에 필요한 행위자·요청 정보가 도메인 이벤트에 없고, 업무 트랜잭션이 없는 감사는 어차피 직접 저장해야 하기 때문이다. [소비자 그룹](../events/consumer-groups.md#감사)

## 현재 적용 사례

Space Session API에서 `SYSTEM_ADMIN`도 OWNER 또는 활성 Membership 권한으로 접근한다. [Space API](../api/space-api.md)
