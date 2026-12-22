# Workers

[Worker Job 유즈케이스](../../../../docs/use-cases/worker-job-use-cases.md)는 통합 Worker에서 항목별로 실행한다. [등록 정책](JobRegistrationPolicy.cs)이 그룹 설정과 처리기를 확인한다. TR-08·FA-03은 [전달 정책](JobDeliveryPolicy.cs)에서 복구를 허용한 대상만 변경한다.

- [WK-01 담당 작업 실행](Executions/ExecuteWorkerJobUseCase.cs)
- [WK-02 영속 알림 등록](../Notifications/Projections/ProjectNotificationsUseCase.cs)
- [WK-03 점유 갱신](LeaseRenewals/RenewJobLeaseUseCase.cs)
- [WK-04 격리 완료](DeadLetterConfirmations/ConfirmJobDeadLetterUseCase.cs)
