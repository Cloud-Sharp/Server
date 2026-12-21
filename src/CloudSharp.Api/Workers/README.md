# 독립 Worker 실행

API, [Outbox Relay](OutboxRelayWorker.cs), [알림 Worker](NotificationWorker.cs)는 각각 별도 프로세스로 실행한다. 배포 전에 기존 DB에 [Outbox·소비자·공유 링크·휴지통 스키마](../../../ops/migrations/README.md)를 적용한다. 세 프로세스가 같은 `ConnectionStrings__PostgreSql`과 `ConnectionStrings__Redis`를 사용해야 한다.

저장소 루트에서 프로세스마다 다음 명령을 하나씩 실행한다.

```powershell
dotnet run --project src/CloudSharp.Api --no-launch-profile -- --outbox-relay
dotnet run --project src/CloudSharp.Api --no-launch-profile -- --notification-worker
```

두 Worker는 HTTP 서버를 열지 않는다. API는 SSE 연결과 Realtime 읽기를 담당하며 자체 발행 루프를 시작하지 않는다. 종료할 때는 각 프로세스에 Ctrl+C 또는 SIGTERM을 보낸다. 중단된 발행은 점유 만료 뒤 다음 Relay가 이어받는다.

- [Relay 운영과 점검 SQL](../../CloudSharp.Infrastructure/Messaging/OutboxRelay/README.md)
- [알림 수신자](../../../docs/events/consumer-groups.md#알림-수신자)와 [Redis 소비 규칙](../../CloudSharp.Infrastructure/Messaging/RedisStreams/README.md)
- [저장소별 수집 경로](../../../docs/adr/outbox-worker.md#저장소별-수집-경로). 파일 분석·휴지통 소비 Worker는 후속 작업이다.
