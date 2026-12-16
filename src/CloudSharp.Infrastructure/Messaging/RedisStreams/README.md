# RedisStreams

[EventStreamCodec](EventStreamCodec.cs)은 `cloudsharp:events`의 `event` 필드를 [공개 이벤트 JSON](../../../../contracts/events/README.md)으로 변환한다.

- API의 [RedisRealtimeStream](RedisRealtimeStream.cs)은 현재 끝에서 시작해 `XREAD`로 이어 읽는다. 일시 단절이면 위치를 유지한다. 기준점 유실과 손상된 화면 이벤트는 전체 재조회 신호로 처리한다.
- [NotificationGroupConsumer](NotificationGroupConsumer.cs)는 `notification` 그룹을 `0-0`에서 생성하고 `XREADGROUP`으로 읽는다. 30초 이상 남아 있는 pending은 `XAUTOCLAIM`으로 인계한다. 담당 범위 밖의 이벤트는 즉시 ACK한다.
- 담당 이벤트는 [실행 이력](../../Notifications/NotificationJob.cs)을 먼저 확인한다. 성공은 커밋 후 ACK한다. 실패는 `FAILED`를 커밋하고 `cloudsharp:events:dlq`의 `failure` 필드에 [격리 메시지](../../../../contracts/events/README.md#dlq-메시지)를 쓴다. `DEAD`로 확정한 뒤 원본을 ACK한다. 미지원 버전·손상된 payload도 원본의 이름과 ID가 유효하면 같은 방식으로 격리한다.
- 이벤트 이름·ID조차 식별할 수 없는 손상은 담당 그룹이나 원본을 확정할 수 없다. 로그를 남기고 ACK를 보류한다. 복구하려면 원본 및 해당 Stream 항목을 확인한다.
