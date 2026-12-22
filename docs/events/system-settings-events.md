# 시스템 설정 이벤트

바이러스 스캔 사용 여부는 File이 아니라 시스템 설정이다. 스캔을 끄면 끈 시각 전에 계획된 검사를 취소하고 파일을 `SKIPPED`로 바꿔야 하므로([FA-04](../use-cases/file-analysis-use-cases.md#스캔-중지-처리-fa-04)) 설정 변경이 이벤트를 남긴다. [바이러스 스캔 정책](../decisions/virus-scan-policy.md) · [소비자 그룹](consumer-groups.md#그룹) · [공통 규칙](README.md#공통-규칙)

Core에는 시스템 설정 도메인과 설정 변경 유즈케이스가 없다. 파일 쪽은 [IMalwareScanPolicyReader](../../src/CloudSharp.Core/Abstractions/Persistence/Files/IMalwareScanPolicyReader.cs)로 현재 값만 읽는다. 설정 endpoint, 저장 위치, Aggregate와 폴더 이름은 시스템 설정 설계에서 정한다. 설정 변경과 같은 트랜잭션에 이벤트를 남겨 Worker Job으로 FA-04를 실행한다는 것은 FA-04에서 정했고, 나머지는 2026-12-16에 확정한 [기본값](#기본값)이다. 공개 계약은 [이벤트 계약](../../contracts/events/README.md#이벤트-목록)에 등록했다.

## 이벤트 목록

| 이벤트 | 기록하는 행위 | 기록 조건 | 추가 정보 | 소비자 |
|---|---|---|---|---|
| `MalwareScanDisabled` | 스캔 끄기 | 켜져 있던 스캔을 끔 | 없음 | `file-analysis` (FA-04) |

`OccurredAt`이 FA-04가 기준으로 쓰는 끈 시각이다. FA-04는 이 시각보다 먼저 계획된 대기·진행 중 검사를 취소한다. (기본값 S1)

## Record 정의

```csharp
using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.SystemSettings.Event;

public sealed record MalwareScanDisabled(long Version, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
```

시스템 전체에 하나뿐인 설정이라 PublicId가 없다. 첫 필드를 `{Aggregate}PublicId`로 두는 [공통 규칙](README.md#record-형태)의 예외다. `Version`은 설정의 변경 후 버전이며, 설정 설계에서 버전을 두지 않으면 뺀다. (기본값 S2)

## 기록하지 않는 경우

- 이미 꺼진 스캔을 다시 끄는 요청
- 스캔 켜기. 다시 켜면 새로 올라오는 파일만 검사하므로 처리할 작업이 없다.
- 대응 단계 변경. FL-03이 요청 시점의 단계로 접근 제한을 계산한다.

설정 변경의 감사는 관리자가 입력한 사유와 함께 업무 트랜잭션에서 직접 저장한다.

## 공개 계약

`MalwareScanDisabled`를 공개 계약으로 등록하고 `file-analysis` 그룹이 받아 FA-04를 실행한다. 대상이 없는 이벤트라 공통 필드의 `aggregateType`과 `aggregatePublicId`를 비우고 payload도 비운다. (기본값 S2)

## 기본값

2026-12-16에 모두 확정했다.

| 기본값 | 내용 | 고르지 않은 대안 |
|---|---|---|
| S1 | 스캔을 끌 때만 `MalwareScanDisabled`를 남긴다. 켤 때와 대응 단계를 바꿀 때는 남기지 않는다. | 설정이 바뀔 때마다 `MalwareScanSettingsChanged`를 남기고 소비자가 꺼짐 여부를 판단한다. 받는 쪽이 없는 이벤트가 늘어난다. |
| S2 | PublicId 없이 `Version`과 `OccurredAt`만 담고 공통 필드의 대상 정보를 비운다. | 설정에도 PublicId를 발급해 공통 규칙을 그대로 따른다. 외부에서 설정을 식별할 일이 없어 쓰이지 않는 값이 생긴다. |
