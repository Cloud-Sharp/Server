# Folder 이벤트

[Folder](../../src/CloudSharp.Core/Domain/Folders/Folder.cs)가 생성과 이름·부모 변경을 기록한다. 내부 [DirectoryEntry](../../src/CloudSharp.Core/Domain/DirectoryEntries/DirectoryEntry.cs)가 바꾼 값도 Folder가 자신의 이벤트로 남긴다. 휴지통 이동·복원·영구 삭제는 [TrashOperation](trash-operation-events.md)이 작업 단위로 기록한다. [공통 규칙](README.md#공통-규칙) · [Folder 도메인 설계](../../.llm/domains/folder.md#이벤트) · [Folder 유즈케이스](../use-cases/folder-use-cases.md)

## 이벤트 목록

| 이벤트 | 기록하는 행위 | 기록 조건 | 추가 정보 | 소비자 |
|---|---|---|---|---|
| `FolderCreated` | `Create` | 폴더를 만듦 | `SpacePublicId`, `MountPublicId` | Realtime `contents.changed` |
| `FolderRenamed` | `Rename`, `UpdateNameAndParent` | 앞뒤 공백을 정리한 이름이 기존과 다름 | `SpacePublicId`, `MountPublicId` | Realtime `contents.changed` |
| `FolderMoved` | `MoveTo`, `UpdateNameAndParent` | 부모 폴더가 기존과 다름 | `SpacePublicId`, `MountPublicId` | Realtime `contents.changed` |

`UpdateNameAndParent`가 이름과 부모를 모두 바꾸면 `FolderRenamed`, `FolderMoved` 순서로 같은 `Version`을 담아 두 건을 남긴다. (기본값 4)

## Record 정의

```csharp
using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.Folders.Event;

public sealed record FolderCreated(
    Guid FolderPublicId, long Version, Guid SpacePublicId, Guid MountPublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record FolderRenamed(
    Guid FolderPublicId, long Version, Guid SpacePublicId, Guid MountPublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record FolderMoved(
    Guid FolderPublicId, long Version, Guid SpacePublicId, Guid MountPublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);
```

이름과 부모 폴더는 담지 않는다. (기본값 2)

## 기록하지 않는 경우

- 같은 이름이나 같은 부모로 바꾸는 요청과 자기 자신을 부모로 지정해 실패한 이동
- `BeginTrash`, `MarkTrashed`, `BeginRestore`, `MarkRestored`, `Restore`, `BeginPurge`, `MarkPurged`. 복원하면서 이름이나 부모가 바뀌어도 기록하지 않는다.

## 공개 계약

세 이벤트 모두 [공개 계약](../../contracts/events/README.md#이벤트-목록)에 `aggregateVersion`, `spacePublicId`, `mountPublicId`를 담는다. 이동 전후 목록을 모두 갱신하도록 Mount 단위로 `contents.changed`를 보낸다.

## 저장 경로

- `Folder`는 변경 전후 이름과 부모를 비교해 [File 이벤트](file-events.md#저장-경로)와 같은 순서로 기록한다. `FolderWriter`가 생성·변경을 등록한 뒤 수집한다.
