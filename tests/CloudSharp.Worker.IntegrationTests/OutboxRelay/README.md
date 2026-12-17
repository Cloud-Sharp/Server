# Outbox Relay 통합 테스트

[EventStreamEndpointTests.Outbox.cs](../../CloudSharp.Api.IntegrationTests/Realtime/EventStreamEndpointTests.Outbox.cs)에서 실제 PostgreSQL·Redis와 API 호스트를 함께 사용한다. 멤버 정지부터 SSE와 알림 저장까지, 예약·경합·점유 인계·중복 전달·손상 격리·Redis 복구를 검증한다.

[EfCoreTransactionExecutorTests](../../CloudSharp.Infrastructure.Tests/Persistence/Transactions/EfCoreTransactionExecutorTests.cs)는 기존 DB용 SQL과 새 EF 스키마의 일치, 조건부 쓰기와 트랜잭션 재시도를 검증한다.
