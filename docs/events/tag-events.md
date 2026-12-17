# Tag 이벤트

[Tag](../../src/CloudSharp.Core/Domain/Tags/Tag.cs)가 생성, 이름·색상 변경, 삭제, 병합을 기록한다. 파일에 붙은 태그 집합의 변경은 [File](file-events.md)이 `FileTagsChanged`로 남긴다. [공통 규칙](README.md#공통-규칙) · [Tag 도메인 설계](../../.llm/domains/tag.md#이벤트) · [Tag 유즈케이스](../use-cases/tag-use-cases.md)

## 이벤트 목록

| 이벤트 | 기록하는 행위 | 기록 조건 | 추가 정보 | 소비자 |
|---|---|---|---|---|
| `TagCreated` | `Create`, `CreateForAutoTag` | 사용자가 만들거나 자동 태그로 시스템이 만듦 | `SpacePublicId` | Realtime `tags.changed` |
| `TagUpdated` | `Rename`, `ChangeColor`, `UpdateNameAndColor` | 이름이나 색상이 실제로 바뀜. 둘 다 바뀌어도 한 건 | `SpacePublicId` | Realtime `tags.changed` |
| `TagDeleted` | `Delete` | `ACTIVE` Tag를 `DELETED`로 바꿈. 파일 연결 정리도 이 한 건에 포함 | `SpacePublicId` | Realtime `tags.changed` |
| `TagsMerged` | `MergeInto` | 원본을 같은 Space의 `ACTIVE` 대상에 병합 | `SpacePublicId`, `TargetTagPublicId` | Realtime `tags.changed` |

`TagDeleted`는 `Delete`에서, `TagsMerged`는 `MergeInto`에서 기록한다. 두 행위가 함께 쓰는 삭제 처리에서 기록하면 병합할 때 `TagDeleted`가 같이 생기므로 그곳에서는 기록하지 않는다.

## Record 정의

```csharp
using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.Tags.Event;

public sealed record TagCreated(
    Guid TagPublicId, long Version, Guid SpacePublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record TagUpdated(
    Guid TagPublicId, long Version, Guid SpacePublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record TagDeleted(
    Guid TagPublicId, long Version, Guid SpacePublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record TagsMerged(
    Guid SourceTagPublicId, long Version, Guid SpacePublicId, Guid TargetTagPublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);
```

`TagsMerged`는 병합되어 사라지는 원본 Tag가 남기며 `SourceTagPublicId`와 `Version`은 원본의 값이다. 이름과 색상은 담지 않는다. (기본값 2)

## 기록하지 않는 경우

- 같은 이름·색상으로 바꾸는 요청과 `DELETED` Tag에 대한 변경·삭제·병합 실패
- `AssignAutoTagKey`. 자동 태그 키만 붙이면 버전도 바뀌지 않는다.
- 병합하면서 대상에 자동 태그 키를 옮기는 변경. 대상 Tag는 이벤트를 남기지 않는다.
- 삭제·병합에 따라 파일 연결을 일괄 정리하거나 옮기는 변경. 파일별 `FileTagsChanged`를 만들지 않는다.

## 공개 계약

[공개 계약](../../contracts/events/README.md#이벤트-목록)에 `aggregateVersion`과 `spacePublicId`를 담는다. `TagsMerged`의 `aggregatePublicId`는 원본이고 `targetTagPublicId`는 병합 대상이다. `tags.changed`를 받으면 태그 목록과 화면에 표시 중인 파일의 태그를 다시 조회한다.

## 저장 경로

- `Create`·`CreateForAutoTag`가 같은 `TagCreated`를 남기고 `TagWriter`에서 수집한다. 태그 생성 전용 이벤트 포트는 제거했다.
- TG-08은 새 Tag의 내부 ID를 얻으려고 중간 저장을 한다. [두 번 저장하는 예](../adr/outbox-worker.md#두-번-저장하는-예)처럼 첫 저장에서 `TagCreated`를 적재한다.
