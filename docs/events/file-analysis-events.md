# FileAnalysis 이벤트

[FileAnalysis](../../src/CloudSharp.Core/Domain/FileAnalyses/FileAnalysis.cs)가 분석 실행의 계획과 종료를 기록한다. 실행마다 계획 한 건과 종료 한 건을 남긴다. 검사 판정과 자동 태그 반영은 [File](file-events.md)이 기록한다. [공통 규칙](README.md#공통-규칙) · [FileAnalysis 도메인 설계](../../.llm/domains/file-analysis.md#이벤트) · [FileAnalysis 유즈케이스](../use-cases/file-analysis-use-cases.md)

## 이벤트 목록

| 이벤트 | 기록하는 행위 | 기록 조건 | 추가 정보 | 소비자 |
|---|---|---|---|---|
| `FileAnalysisPlanned` | `Create`, `ScheduleRetry` | 새 실행을 만듦. 재시도도 새로 만든 실행이 기록한다. | `AnalysisType`, `AvailableAt` | `malware-scan` 또는 `metadata` |
| `FileAnalysisCompleted` | `Complete` | `PROCESSING → COMPLETED` | `SpacePublicId`, `MountPublicId`, `FilePublicId`, `AnalysisType` | Realtime `file.analysis.changed` |
| `FileAnalysisPartiallyCompleted` | `CompletePartial` | `PROCESSING → PARTIAL` | `SpacePublicId`, `MountPublicId`, `FilePublicId`, `AnalysisType`, `ErrorCode` | Realtime `file.analysis.changed` |
| `FileAnalysisFailed` | `Fail`, `CancelMalwareScan` | `FAILED`로 끝남. 실행 실패, 시간 초과, 대상 없음, 스캔 중지 취소를 가리지 않는다. | `SpacePublicId`, `MountPublicId`, `FilePublicId`, `AnalysisType`, `ErrorCode` | Realtime `file.analysis.changed` |

`AvailableAt`은 즉시 실행이면 `now`, 지연 실행이면 호출자가 정책으로 계산한 UTC 시각이다. 매퍼는 이 값을 Outbox의 `available_at`에 넣고 `OccurredAt`과 섞지 않는다. `ScheduleRetry`는 내부에서 `Create`로 다음 실행을 만들므로 계획은 그 새 실행이 한 번만 기록한다.

FA-03이 기존 실행의 전달 누락을 확인하면 복구 흐름이 그 실행의 PublicId로 `FileAnalysisPlanned`를 만들어 [공통 수집기](../adr/outbox-worker.md#상태-변경-없는-재전달)에 등록한다.

## Record 정의

```csharp
using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.FileAnalyses.Event;

public sealed record FileAnalysisPlanned(
    Guid FileAnalysisPublicId, FileAnalysisType AnalysisType, DateTimeOffset AvailableAt, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record FileAnalysisCompleted(
    Guid FileAnalysisPublicId, Guid SpacePublicId, Guid MountPublicId, Guid FilePublicId, FileAnalysisType AnalysisType, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record FileAnalysisPartiallyCompleted(
    Guid FileAnalysisPublicId, Guid SpacePublicId, Guid MountPublicId, Guid FilePublicId, FileAnalysisType AnalysisType, string ErrorCode, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record FileAnalysisFailed(
    Guid FileAnalysisPublicId, Guid SpacePublicId, Guid MountPublicId, Guid FilePublicId, FileAnalysisType AnalysisType, string ErrorCode, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);
```

`FileAnalysis`에는 버전이 없어 `Version`을 두지 않는다. (기본값 1) `FileAnalysisPartiallyCompleted`의 `ErrorCode`는 `CompletePartial`에 넘긴 경고 코드다. 스캔 중지 취소의 `ErrorCode`는 `ErrorCodes.FileAnalysis.ScanDisabled`다. 분석 결과 JSON은 담지 않는다.

## 기록하지 않는 경우

- `Start`의 실행 점유
- `PROCESSING`이 아닌 실행의 종료 실패와 취소 조건에 맞지 않는 `CancelMalwareScan` 실패
- `ScheduleRetry`를 호출한 기존 실행. 기존 실행은 끝날 때 이미 종료 이벤트를 남겼다.

## 공개 계약

[공개 계약](../../contracts/events/README.md#이벤트-목록)에서 `analysisPublicId`는 `aggregatePublicId`와 같다. `FileAnalysisPlanned`는 `MALWARE_SCAN`이면 `malware-scan`, `METADATA`·`THUMBNAIL`이면 `metadata`가 담당한다. 유형이나 버전을 해석할 수 없으면 `file-analysis`가 격리한다. 종료 이벤트는 `spacePublicId`, `mountPublicId`, `filePublicId`로 현재 조회 권한을 확인한 뒤 `file.analysis.changed`를 보낸다. 분석 종료만으로 알림을 저장하지 않는다. 검사 실패 알림의 원천은 파일에 판정이 반영된 `FileScanFailed`다.

## 저장 경로

- `Create`와 `ScheduleRetry`가 UTC `availableAt`을 받아 한 번만 계획을 기록한다. [예약 작업](../adr/outbox-worker.md#스냅샷과-예약-작업)을 따른다.
- [FileAnalysisWriter](../../src/CloudSharp.Infrastructure/Persistence/Repositories/FileAnalyses/FileAnalysisWriter.cs)가 계획과 종료를 수집한다. 상태 또는 JobId가 달라지면 저장이 실패하고 이번 트랜잭션의 이벤트도 롤백된다. FA-03에서 상태 변경 없이 다시 전달할 때만 `IEventCollector`를 쓴다.
