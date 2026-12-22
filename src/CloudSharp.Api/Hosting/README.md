# Hosting

[Program.cs](../Program.cs)는 기본 모드에서 HTTP와 SSE를 시작한다. `--worker`를 지정하면 [WorkerHost](WorkerHost.cs)가 HTTP 서버 없이 Outbox Relay와 그룹별 소비자를 함께 실행한다. 저장소와 분석 어댑터는 `AddWorkerGroups`보다 먼저 등록해야 해당 그룹이 열린다. [실행 명령과 기존 옵션 전환](../Workers/README.md)
