# Workers

Worker가 받은 메시지 한 건을 실행하는 파이프라인이다. 업무 유즈케이스를 감싸므로 `IUseCase`가 아니다. 이 폴더는 유즈케이스를 부르지만, 유즈케이스는 이 폴더를 참조하지 않는다.

- [WorkerJobPipeline](WorkerJobPipeline.cs) — [WK-01](../../../docs/use-cases/worker-job-use-cases.md#담당-작업-실행-wk-01). 담당·중복·계약을 확인하고 실행 이력을 확보한 뒤 처리기를 부른다.
- [실행 이력 정책](JobExecutionPolicy.cs), [실패 정책](JobFailurePolicy.cs) — 이력과 처리기 결과로 다음 동작을 정한다.
- [등록 정책](JobRegistrationPolicy.cs) — 시작할 때 그룹 설정과 처리기를 확인한다.

[처리기](Handlers/)는 이벤트를 업무 명령으로, 업무 결과를 [JobOutcome](../Abstractions/Messaging/IJobHandler.cs)으로 바꾼다. [업무별 호출](../../../docs/use-cases/worker-job-use-cases.md#업무별-호출)

- [알림](Handlers/NotificationJobHandler.cs)은 WK-01의 트랜잭션 안에서 실행한다.
- [휴지통](Handlers/ProcessTrashOperationJobHandler.cs), [분석 계획](Handlers/PlanFileAnalysesJobHandler.cs), [스캔 중지](Handlers/CancelPendingMalwareScansJobHandler.cs), [분석 실행](Handlers/ExecuteFileAnalysisJobHandler.cs)은 [LeasedJobHandler](Handlers/LeasedJobHandler.cs)를 상속하고 점유 후 실행한다.
