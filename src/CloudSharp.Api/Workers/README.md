# Workers

[알림 Worker](NotificationWorker.cs)는 API와 별도 프로세스로 실행한다. 저장소 루트에서 아래 명령을 사용한다.

```powershell
dotnet run --project src/CloudSharp.Api --no-launch-profile -- --notification-worker
```

기존 API와 동일한 `ConnectionStrings__PostgreSql`과 `ConnectionStrings__Redis`를 설정한다. 기존 DB의 [스키마 변경](../../../ops/migrations/README.md#event-consumers)은 배포 전에 적용한다. Worker 모드에서는 HTTP 서버를 열지 않는다.

- [알림 수신자](../../../docs/events/consumer-groups.md#알림-수신자)와 [Redis 소비 규칙](../../CloudSharp.Infrastructure/Messaging/RedisStreams/README.md)을 따른다.
- Outbox 적재와 Relay, 파일 분석·휴지통 그룹 실행, 수동 재시도는 이 실행 모드에 포함되지 않는다.
