# Workers

[Worker Job 유즈케이스](../../../../docs/use-cases/worker-job-use-cases.md)의 명령, 검증, 결과와 DI 등록을 작성했다. 유효한 입력의 업무 로직은 구현 전이다. 운영 중인 알림 소비 경로에는 아직 연결하지 않았다.

- [WK-01 담당 작업 실행](Executions/ExecuteWorkerJobUseCase.cs)
- [WK-02 영속 알림 등록](../Notifications/Projections/ProjectNotificationsUseCase.cs)
- [WK-03 점유 갱신](LeaseRenewals/RenewJobLeaseUseCase.cs)
- [WK-04 격리 완료](DeadLetterConfirmations/ConfirmJobDeadLetterUseCase.cs)
