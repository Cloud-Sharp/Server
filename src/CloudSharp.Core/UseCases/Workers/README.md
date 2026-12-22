# Workers

[Worker Job 유즈케이스](../../../../docs/use-cases/worker-job-use-cases.md)는 통합 Worker에서 항목별로 실행한다. [등록 정책](JobRegistrationPolicy.cs)이 그룹 설정과 처리기를 확인한다. TR-08·FA-03은 [전달 정책](JobDeliveryPolicy.cs)에서 복구를 허용한 대상만 변경한다.

- [WK-01 담당 작업 실행](Executions/ExecuteWorkerJobUseCase.cs)
- [WK-02 영속 알림 등록](../Notifications/Projections/ProjectNotificationsUseCase.cs)
- [WK-03 점유 갱신](LeaseRenewals/RenewJobLeaseUseCase.cs)
- [WK-04 격리 완료](DeadLetterConfirmations/ConfirmJobDeadLetterUseCase.cs)

처리기는 이벤트를 업무 명령으로, 업무 결과를 [JobOutcome](../../Abstractions/Messaging/IJobHandler.cs)으로 바꾼다. [업무별 호출](../../../../docs/use-cases/worker-job-use-cases.md#업무별-호출)

- [알림](NotificationJobHandler.cs)은 WK-01의 트랜잭션 안에서 실행한다.
- [휴지통](ProcessTrashOperationJobHandler.cs), [분석 계획](PlanFileAnalysesJobHandler.cs), [스캔 중지](CancelPendingMalwareScansJobHandler.cs), [분석 실행](ExecuteFileAnalysisJobHandler.cs)은 [LeasedJobHandler](LeasedJobHandler.cs)를 상속하고 점유 후 실행한다.
