# RedisStreams

[EventStreamCodec](EventStreamCodec.cs)은 `cloudsharp:events`의 `event` 필드를 [공개 이벤트 JSON](../../../../contracts/events/README.md)으로 변환한다.

- API의 [RedisRealtimeStream](RedisRealtimeStream.cs)은 현재 끝에서 시작해 `XREAD`로 이어 읽는다. 일시 단절이면 위치를 유지한다. 기준점 유실과 손상된 화면 이벤트는 전체 재조회 신호로 처리한다.
- 통합 Worker의 [ConsumerGroupRunner](ConsumerGroupRunner.cs)는 활성 그룹을 `0-0`부터 만들고 `NOGROUP`이면 다시 생성한다. `XAUTOCLAIM` 한 배치 뒤에는 `XREADGROUP >`로 새 메시지도 읽는다. 항목마다 별도 scope에서 WK-01을 호출한다.
- 카탈로그에 있는 다른 그룹의 이벤트는 ACK한다. 미등록 종류와 식별 불가 항목은 해당 메시지만 보류하고 경보한다. 한 항목의 장애가 같은 배치의 나머지 처리를 중단시키지 않는다.
- 알림과 성공 이력은 한 번에 커밋한다. 점유 작업은 [JobHeartbeat](JobHeartbeat.cs)가 별도 scope에서 WK-03을 호출하고 갱신이 커밋된 뒤에만 `XCLAIM JUSTID`로 유휴 시간을 갱신한다.
- `FAILED`를 확인하면 [DLQ 전송](../DeadLetter/README.md)을 이어가고 WK-04가 `DEAD`를 확인한 뒤 ACK한다. 종료 요청 후에는 신규 읽기와 다음 항목 시작을 멈추고 진행 중인 작업에만 그룹별 유예 시간을 적용한다.
- 기존 단독 실행 모드의 [NotificationGroupConsumer](NotificationGroupConsumer.cs)는 통합 호스트에 등록하지 않는다.
