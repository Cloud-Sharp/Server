# File 이벤트

[File](../../src/CloudSharp.Core/Domain/Files/File.cs)이 생성, 이름·부모 변경, 검사 판정, 악성 파일 격리 해제, 태그 집합 변경을 기록한다. 내부 [DirectoryEntry](../../src/CloudSharp.Core/Domain/DirectoryEntries/DirectoryEntry.cs)가 바꾼 이름과 부모도 File이 자신의 이벤트로 남긴다. 휴지통 이동·복원·영구 삭제는 [TrashOperation](trash-operation-events.md)이 작업 단위로 기록한다. [공통 규칙](README.md#공통-규칙) · [File 도메인 설계](../../.llm/domains/file.md#이벤트) · [File 유즈케이스](../use-cases/file-use-cases.md)

## 이벤트 목록

| 이벤트 | 기록하는 행위 | 기록 조건 | 추가 정보 | 소비자 |
|---|---|---|---|---|
| `FileCreated` | `Create` | 업로드 완료 트랜잭션에서 파일을 만듦 | `SpacePublicId`, `MountPublicId` | `file-analysis` + Realtime `contents.changed` |
| `FileRenamed` | `Rename`, `UpdateNameAndParent` | 앞뒤 공백을 정리한 이름이 기존과 다름 | `SpacePublicId`, `MountPublicId` | Realtime `contents.changed` |
| `FileMoved` | `MoveTo`, `UpdateNameAndParent` | 부모 폴더가 기존과 다름 | `SpacePublicId`, `MountPublicId` | Realtime `contents.changed` |
| `FileScanPassed` | `MarkScanPassed` | `PENDING` 검사를 `PASSED`로 확정 | `SpacePublicId`, `MountPublicId` | Realtime `file.scan.changed` |
| `FileScanFailed` | `MarkScanFailed` | `PENDING` 검사를 `FAILED`로 확정 | `SpacePublicId`, `MountPublicId` | `notification` + Realtime `file.scan.changed` |
| `FileMalwareDetected` | `MarkScanMalicious` | `PENDING` 검사를 `MALICIOUS`로 확정 | `SpacePublicId`, `MountPublicId`, `UploaderPublicId` | `notification` + Realtime `file.scan.changed` |
| `FileMalwareReleased` | `ReleaseMalware` | 해제한 적 없는 `MALICIOUS` 파일을 처음 해제 | `SpacePublicId`, `MountPublicId`, `UploaderPublicId` | `notification` + Realtime `file.scan.changed` |
| `FileTagsChanged` | `MarkTagsChanged` | 사용자의 교체나 자동 태그로 태그 집합이 실제로 바뀜 | `SpacePublicId`, `MountPublicId` | Realtime `contents.changed` |

`UpdateNameAndParent`가 이름과 부모를 모두 바꾸면 `FileRenamed`, `FileMoved` 순서로 두 건을 남긴다. 두 이벤트의 `Version`은 같다. (기본값 4) 태그 집합이 바뀌었는지는 유즈케이스가 판단하고 바뀐 경우에만 `MarkTagsChanged`를 호출한다.

## Record 정의

```csharp
using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.Files.Event;

public sealed record FileCreated(
    Guid FilePublicId, long Version, Guid SpacePublicId, Guid MountPublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record FileRenamed(
    Guid FilePublicId, long Version, Guid SpacePublicId, Guid MountPublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record FileMoved(
    Guid FilePublicId, long Version, Guid SpacePublicId, Guid MountPublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record FileScanPassed(
    Guid FilePublicId, long Version, Guid SpacePublicId, Guid MountPublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record FileScanFailed(
    Guid FilePublicId, long Version, Guid SpacePublicId, Guid MountPublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record FileMalwareDetected(
    Guid FilePublicId, long Version, Guid SpacePublicId, Guid MountPublicId, Guid UploaderPublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record FileMalwareReleased(
    Guid FilePublicId, long Version, Guid SpacePublicId, Guid MountPublicId, Guid UploaderPublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record FileTagsChanged(
    Guid FilePublicId, long Version, Guid SpacePublicId, Guid MountPublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);
```

이름과 부모 폴더는 담지 않는다. (기본값 2) `ReleaseMalware`는 해제 시각으로 `now`를 저장하므로 공개 payload의 `releasedAt`은 `OccurredAt`과 같다.

## 기록하지 않는 경우

- 같은 이름이나 같은 부모로 바꾸는 요청
- `SkipScan`으로 검사를 생략한 경우와 `PENDING`이 아니거나 영구 삭제된 파일에 판정을 반영하지 못한 경우
- `RequestRescan`. 재검사는 새 [FileAnalysis](file-analysis-events.md)의 `FileAnalysisPlanned`로 알린다.
- 이미 해제한 파일에 `ReleaseMalware`를 다시 호출한 멱등 성공. 관리자가 입력한 사유는 감사 기록에만 남긴다.
- `BeginTrash`, `MarkTrashed`, `BeginRestore`, `MarkRestored`, `Restore`, `BeginPurge`, `MarkPurged`. 복원하면서 이름이나 부모가 바뀌어도 기록하지 않는다.

## 공개 계약

[공개 계약](../../contracts/events/README.md#이벤트-목록)에 변경 후 버전과 `spacePublicId`, `mountPublicId`를 넣는다. 파일 식별자는 `aggregatePublicId`다. `FileCreated`만 FA-01을 시작한다. 생성과 이름·위치·태그 변경은 목록을, 검사 판정과 해제는 해당 파일의 검사 상태를 갱신한다.

`notification` 그룹은 탐지 시 업로더·Space 소유자·활성 관리자·시스템 관리자, 해제 시 업로더, 검사 실패 시 시스템 관리자에게 알림을 저장한다. 탐지와 해제에는 `uploaderPublicId`를 포함한다. 검사 중간 실패와 분석 종료는 중복 알림을 만들지 않는다. [알림 수신자](consumer-groups.md#알림-수신자)

## 구현할 때 바꿀 코드

- [ADR](../adr/outbox-worker.md#도메인-이벤트의-발생)에 따라 File이 DirectoryEntry가 바꾼 항목을 알아야 한다. 지금 `DirectoryEntry`의 `Rename`·`MoveTo`·`UpdateNameAndParent`는 성공 여부만 돌려준다.
- `IFileScanEventWriter`, `IFileMalwareReleasedEventWriter`, `IFileTagsChangedEventWriter`는 각 행위의 이벤트로 바꾼 뒤 제거한다.
