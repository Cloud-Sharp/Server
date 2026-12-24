# API와 Worker 실행

같은 `CloudSharp.Api` 빌드로 API 1개와 Worker 1개를 실행한다. 두 프로세스는 같은 `ConnectionStrings__PostgreSql`과 `ConnectionStrings__Redis`를 사용한다.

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
| `--worker` | [WorkerHost](../Hosting/WorkerHost.cs)가 [Outbox Relay](OutboxRelayWorker.cs)와 [그룹별 소비자](ConsumerGroupWorker.cs)를 독립된 백그라운드 서비스로 실행한다. 휴지통·분석 그룹은 [필요한 어댑터와 포트가 등록되면](../../../docs/adr/consumer-group-execution.md#활성화-조건) 열린다. 어댑터가 없는 지금은 `notification`만 연다. HTTP 포트를 열지 않는다. |
| `--outbox-relay` | 기존 배포 호환용으로 Relay만 실행한다. |
| `--notification-worker` | 기존 [알림 전용 서비스](NotificationWorker.cs)를 단독 실행한다. 미등록 이벤트도 ACK하므로 새 이벤트를 발행하기 전에 전체 배포를 `--worker`로 전환한다. |

## 설정

활성 그룹은 등록된 어댑터로 정해지며, 따로 켜고 끄는 설정은 없다. 열지 못한 그룹이 있으면 시작할 때 빠진 포트 이름을 Warning으로 남긴다. `Workers:ConsumerGroups:{group}`에 실행 방식 `Mode`, 동시 실행 수 `Concurrency`(1), 시간 값 `LeaseDuration`, `HeartbeatInterval`, `ClaimIdle`, `ShutdownGrace`를 지정할 수 있다. 시간은 `00:00:30` 형식이다. [기본값 및 제약](../../../docs/adr/consumer-group-execution.md#8-그룹별-설정)을 위반하거나 활성 그룹의 처리기가 중복·누락된 경우 시작을 거부한다. 호스트 종료 제한 `shutdownTimeoutSeconds` 기본값은 45초다.

복구 유즈케이스는 통합 Worker에 등록하며, 해당 그룹이 열리면 [RecoveryWorker](RecoveryWorker.cs)가 주기마다 실행한다. 첫 실행도 한 주기 뒤다. `Workers:DeliveryGracePeriod` 기본값은 1분이다. 발행 후 이 시간이 지났는데 담당 그룹 이력이 없으면 재발행을 보류하고 같은 그룹·EventId의 경보를 5분 동안 제한한다.

- `Workers:Trash:BatchSize`는 한 트랜잭션에서 바꾸는 하위 항목 수이며 기본값은 100(제안)이다. 휴지통 작업의 도메인 lease는 `trash` 그룹의 `LeaseDuration`을, 최대 시도 수는 `Workers:TrashRecovery:MaxAttempts`를 쓴다.
- `Workers:TrashRecovery:Interval`과 `Workers:FileAnalysis:Maintenance:Interval`은 TR-08과 FA-03의 실행 주기다. 기본값은 모두 1분(제안)이고 1ms보다 짧으면 시작을 거부한다.
- `Workers:TrashRecovery`의 기본값은 `PendingDelay` 1분, `MaxAttempts` 5회, `InitialBackoff` 30초, `MaximumBackoff` 5분, `Jitter` 5초다.
- `Workers:FileAnalysis:Maintenance`의 `GracePeriod`는 1분, `UnplannedFileLookback`은 24시간, `BatchSize`는 100이다. `Retry`는 초기 30초, 상한 5분, jitter 5초다. `Executors:{MalwareScan|Metadata|Thumbnail}`의 기본 `Timeout`은 2분, `MaxAttempts`는 3회, `SchemaVersion`은 1이다. 업무 그룹을 열기 전에 실제 공급자와 시간 상한, 재시도 간격을 정한다. 수동 재시도도 같은 실행기 정보를 새 실행에 기록하므로 API와 Worker 프로세스에 같은 `Workers:FileAnalysis`를 준다.
- `Workers:FileAnalysis`에서 실행기별 `SchemaVersion`은 현재 1만 지원한다. `ResultWriteRetryCount`는 0 이상(기본 2), `ScanCancellationBatchSize`는 1 이상(기본 100)이어야 한다. 이 조건을 벗어나면 메시지를 읽기 전에 시작을 거부하며, API 호스트도 같은 검사로 시작을 거부한다.

## 전환과 재시작

1. 기존 Relay 및 알림 전용 서비스를 중지한다. 두 시작 명령을 `--worker` 서비스 하나로 교체한다. 실행 옵션을 섞어 지정하면 시작 시 오류가 발생한다.
2. 기존 Redis 그룹과 DB 실행 이력을 유지한다. Worker가 중단된 동안 커밋된 이벤트는 Outbox에 남는다. 재시작하면 발행 가능한 행부터 처리하며 선점 중이던 행은 점유 만료 후 다시 발행한다.
3. Ctrl+C 또는 SIGTERM으로 Worker를 종료하면 두 서비스에 함께 종료를 요청한다. ACK하지 못한 메시지는 재시작 후 30초 이상 유휴 상태일 때 인계해 기존 실행 이력을 확인한다.

- [Relay 운영과 점검 SQL](../../CloudSharp.Infrastructure/Messaging/OutboxRelay/README.md)
- [알림 수신자](../../../docs/events/consumer-groups.md#알림-수신자)와 [Redis 소비 규칙](../../CloudSharp.Infrastructure/Messaging/RedisStreams/README.md)
- [저장소별 수집 경로](../../../docs/adr/outbox-worker.md#저장소별-수집-경로)
