# API와 Worker 실행

같은 `CloudSharp.Api` 빌드로 API 1개와 Worker 1개를 실행한다. 두 프로세스는 같은 `ConnectionStrings__PostgreSql`과 `ConnectionStrings__Redis`를 사용한다. 기존 DB에는 배포 전에 [Outbox·소비자·공유 링크·휴지통 스키마](../../../ops/migrations/README.md)를 적용한다.

저장소 루트에서 한 번 빌드하고 두 터미널에서 각각 실행한다.

```powershell
dotnet build src/CloudSharp.Api

# 터미널 1 · HTTP API와 SSE
dotnet run --project src/CloudSharp.Api --no-build

# 터미널 2 · Outbox Relay와 알림 소비자
dotnet run --project src/CloudSharp.Api --no-build --no-launch-profile -- --worker
```

배포 디렉터리에서는 API를 `dotnet CloudSharp.Api.dll`로, Worker를 `dotnet CloudSharp.Api.dll --worker`로 시작한다.

| 모드 | 실행하는 작업 |
|---|---|
| 기본 | HTTP, SSE 연결과 Realtime 읽기. Relay와 알림 소비 루프는 시작하지 않는다. |
| `--worker` | [WorkerHost](../Hosting/WorkerHost.cs)가 [Outbox Relay](OutboxRelayWorker.cs)와 [알림 소비자](NotificationWorker.cs)를 각각 독립된 백그라운드 서비스로 실행한다. HTTP 포트를 열지 않는다. |
| `--outbox-relay` | 기존 배포 호환용으로 Relay만 실행한다. |
| `--notification-worker` | 기존 배포 호환용으로 `notification` 그룹만 소비한다. |

## 전환과 재시작

1. 기존 Relay 및 알림 전용 서비스를 중지하고 두 시작 명령을 `--worker` 서비스 하나로 교체한다. 실행 옵션을 섞어 지정하면 시작 시 오류가 발생한다.
2. 기존 Redis 그룹과 DB 실행 이력을 유지한다. Worker가 중단된 동안 커밋된 이벤트는 Outbox에 남는다. 재시작하면 발행 가능한 행부터 처리하며 선점 중이던 행은 점유 만료 후 다시 발행한다.
3. Ctrl+C 또는 SIGTERM으로 Worker를 종료하면 두 서비스에 함께 종료를 요청한다. ACK하지 못한 메시지는 재시작 후 30초 이상 유휴 상태일 때 인계해 기존 실행 이력을 확인한다.

- [Relay 운영과 점검 SQL](../../CloudSharp.Infrastructure/Messaging/OutboxRelay/README.md)
- [알림 수신자](../../../docs/events/consumer-groups.md#알림-수신자)와 [Redis 소비 규칙](../../CloudSharp.Infrastructure/Messaging/RedisStreams/README.md)
- [저장소별 수집 경로](../../../docs/adr/outbox-worker.md#저장소별-수집-경로). 파일 분석·휴지통 소비 Worker는 후속 작업이다.
