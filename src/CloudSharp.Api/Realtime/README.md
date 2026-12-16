# Realtime

세션으로 인증한 `GET /api/v2/events/stream` 연결을 관리한다. API 프로세스별로 [RealtimeHub](RealtimeHub.cs)가 공용 Stream을 읽고 [EventStreamEndpoint](EventStreamEndpoint.cs)가 연결마다 최신 권한을 검사해 신호를 보낸다.

- 화면 신호에는 `id`가 없다. Redis 단절 시 마지막 위치를 유지하고 위치가 사라지면 `realtime.reset`을 보낸다. SSE를 다시 열면 화면을 새로 조회한다.
- `notification.created`에만 사용자의 보호된 `id`가 있다. 저장된 알림을 2초마다 조회하고 재연결 시 `Last-Event-ID` 이후를 보충한다. 유효하지 않은 커서에는 `stream.reset`으로 알림 목록 재조회를 요청한다.
- 신호별 대상, 권한과 필드는 [소비자 그룹](../../../docs/events/consumer-groups.md#realtime-소비자)을 따른다.
