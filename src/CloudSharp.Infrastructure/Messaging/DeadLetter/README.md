# DeadLetter

[DeadLetterWriter](DeadLetterWriter.cs)는 WK-01이 커밋한 실패와 수신한 원본 JSON을 [계약](../../../../contracts/events/README.md#dlq-메시지)에 따라 `cloudsharp:events:dlq`의 `failure` 필드에 쓴다. 전송과 WK-04 확정 사이에 중단되면 같은 FailureId로 다시 쓸 수 있다. 자동 소비와 수동 재시도 API는 제공하지 않는다.
