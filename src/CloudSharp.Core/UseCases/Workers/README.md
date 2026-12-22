# Workers

실행 이력을 다루는 [Worker Job 유즈케이스](../../../../docs/use-cases/worker-job-use-cases.md)다. 메시지를 실행하는 WK-01과 처리기는 [Worker 파이프라인](../../Workers/README.md)에 있다.

- [WK-02 영속 알림 등록](../Notifications/Projections/ProjectNotificationsUseCase.cs)
- [WK-03 점유 갱신](LeaseRenewals/RenewJobLeaseUseCase.cs)
- [WK-04 격리 완료](DeadLetterConfirmations/ConfirmJobDeadLetterUseCase.cs)

FA-03·TR-06·TR-08은 [전달 정책](JobDeliveryPolicy.cs)에서 복구를 허용한 대상만 변경한다.
