# Notifications

통합 Worker의 [WK-01](../../CloudSharp.Core/UseCases/Workers/Executions/ExecuteWorkerJobUseCase.cs)과 기존 단독 모드의 [NotificationJob](NotificationJob.cs)은 이벤트와 그룹을 기준으로 짧은 트랜잭션을 직렬화한다. 중복 전달은 기존 실행 결과에서 이어가므로 수신자의 권한이 바뀌어도 같은 알림의 대상이 늘지 않는다.

[NotificationStore](NotificationStore.cs)는 [알림 규칙](../../../docs/events/consumer-groups.md#알림-수신자)에 따라 수신자를 고르고 사용자 ID 순으로 잠근다. 같은 사용자의 ID 발급 순서와 커밋 순서가 맞아야 커서 조회가 먼저 발급된 알림을 건너뛰지 않는다. 알림과 성공 이력은 함께 커밋한다.
