# Outbox

[Outbox 적재 설계](../../../../docs/adr/outbox-worker.md#이벤트-수집과-적재)에 따라 구현할 영역이다.

- Repository 공통 헬퍼가 실제로 등록한 변경의 도메인 이벤트를 현재 시도에 수집한다. EF와 Dapper 모두 같은 수집기를 쓴다.
- UnitOfWork가 아직 저장하지 않은 이벤트를 [공개 계약](../../../../contracts/events/README.md)에 따라 변환하고 업무 변경과 함께 저장한다.
- Relay는 커밋된 행을 선점해 공용 Stream에 발행한다. 그룹별 처리 결과는 별도 실행 이력에서 관리한다.
