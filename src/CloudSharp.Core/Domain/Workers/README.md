# Workers

[WorkerJobExecution](WorkerJobExecution.cs)은 이벤트와 소비자 그룹별 실행 이력을 관리한다. 알림은 한 트랜잭션에서 성공·실패 이력을 기록한다. 점유 작업은 회차와 만료 시각을 검사하고 인계 때도 JobId를 유지한다.

[저장소 계약](../../Abstractions/Persistence/Workers/IJobExecutionRepository.cs) · [실행과 중복 정책](../../../../docs/policies/worker-job-policies.md#실행과-중복)
