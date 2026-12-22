# Messaging

소비 경로는 API의 [IRealtimeStream](IRealtimeStream.cs)과 Worker의 [INotificationConsumer](INotificationConsumer.cs)로 나뉜다. [EventCatalog](../../Messaging/EventCatalog.cs)에 공개 매핑과 소비자를 함께 등록한다. 소비자가 없는 이벤트에는 `[InternalOnly]`를 붙인다.

업무 변경은 Aggregate에 기록한다. 저장소가 수락한 변경을 수집하고 UnitOfWork가 커밋 전에 검증한다. 상태 변경 없이 새로 전달하는 경우에만 [IEventCollector.Add](IEventCollector.cs)를 트랜잭션 안에서 호출한다. [IOutboxRelay](IOutboxRelay.cs)는 별도 프로세스에서 커밋된 행을 읽는다.

공유 링크·휴지통·파일 분석도 저장소에서 같은 수집기에 등록한다. [저장소별 수집 경로](../../../../docs/adr/outbox-worker.md#저장소별-수집-경로)에 동시성 검사와 수집 조건을 정리했다.
