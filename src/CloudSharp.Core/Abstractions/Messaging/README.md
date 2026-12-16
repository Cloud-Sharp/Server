# Messaging

현재 업무별 `EventWriter` 7개는 [전환 계획](../../../../docs/adr/outbox-worker.md#기존-포트-전환)에 따라 단계적으로 제거한다. 새 업무 이벤트는 도메인 행위에서 기록하고 저장 과정에서 수집한다. 이벤트별 메서드를 추가하지 않는다.

상태 변경 없이 작업을 다시 요청하는 경로에만 공통 `IEventCollector.Add(IDomainEvent)`를 도입한다. 이 포트는 현재 트랜잭션 시도의 메모리 수집기에만 추가한다. [수집과 적재](../../../../docs/adr/outbox-worker.md#이벤트-수집과-적재)
