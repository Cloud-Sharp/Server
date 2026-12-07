---
name: cloudsharp-use-case-unit-tests
description: >
  CloudSharp Core 유즈케이스의 ExecuteAsync 기대 동작을 정의하거나 검토할 때 사용한다.
  입력, 상태, 결과, 저장·동시성 계약을 docs/tests/core의 YAML 유닛 테스트 명세로 작성한다.
---

# CloudSharp Core 유즈케이스 유닛 테스트 명세

## 계약 확인

- `CLAUDE.md`의 설계 문서 우선순위에 따라 `docs/use-cases/`에서 대상 유즈케이스를 찾는다. 계약 확인에 필요한 `ExecuteAsync`, Command·Query, validator, 결과 DTO, 도메인 메서드와 Core 포트만 읽는다.
- 기존 시나리오는 `docs/tests/core/`의 해당 문서에서 확인한다. 문서와 Core 계약만으로 확인이 어려운 경우 기존 테스트 코드에서 관련 케이스만 읽는다. 설계와 코드가 다르면 명세에 적용한 근거를 남기고, 기대 결과를 결정할 수 없는 사항은 해당 유즈케이스의 `open_questions`에 기록한다.

## YAML 명세 작성

산출물은 `docs/tests/core/<기능>-test-cases.yaml`의 명세로 한정한다. 같은 기능의 YAML을 갱신할 때는 기존 케이스 ID를 유지한다. `source`는 저장소 루트 기준 설계 문서 경로이고, 유즈케이스 `id`에는 설계 ID가 있으면 그 값을, 없으면 핸들러 이름을 쓴다. 케이스마다 고유 `id`, 사전 상태·의존성 응답인 `given`, 실행할 요청인 `when`, 관찰할 결과인 `then`을 짧게 적는다.

```yaml
use_cases:
  - id: SP-08
    entrypoint: GetSpaceQuotaUseCase.ExecuteAsync
    source: docs/use-cases/space-use-cases.md
    cases:
      - id: SP-08-01
        given: 인가 시점의 Space 버전은 5이고 저장소는 같은 ACTIVE Space의 버전 6을 반환한다.
        when: 해당 인가 컨텍스트로 GetSpaceQuotaQuery를 실행한다.
        then:
          - 성공 결과에 최신 Space의 용량과 버전 6을 반환한다.
```

## 시나리오 선택과 검토

- 대상 유즈케이스가 맡는 분기에서 서로 다른 결과를 검증할 케이스를 고른다. 입력 오류에는 실제 `ErrorCode`·`PropertyName`과 조기 거부 시 호출하지 않을 포트를 기록한다. 시간에 따라 결과가 달라지면 고정 UTC 시각을 사용한다.
- 조회와 업무 검증은 인가에 사용한 스냅샷과 포트에서 읽은 최신 상태·소유권·관계를 필요에 따라 구분한다. 결과의 PublicId·버전·유효 권한과 필터링 후 페이지 제한은 해당 유즈케이스의 계약에 맞춰 적는다.
- 변경은 관찰한 이전 버전으로 등록하는지, 조회 시 버전 불일치와 저장 중 동시성 충돌을 어떻게 처리하는지 구분한다. 생략·명시적 null·무변경이 각각 의미가 있으면 별도 케이스로 적는다. 무변경 시 필요한 버전 검사와 버전·수정 시각 보존을 기록한다.
- 등록·저장·커밋·롤백은 계약에 의미가 있는 경우 각각 기록한다. 다중 쓰기의 중간 실패는 후속 쓰기 중단과 롤백 요청을 확인한다. HTTP 계약과 실제 DB 반영·원자성은 통합 테스트 범위다.

설치된 YAML 파서가 있으면 구문을 확인한다. 케이스 ID 중복과 계약에 맞는 기대 결과를 점검한 뒤 저장 경로, 케이스 수, 미결 사항을 보고한다.

이 스킬은 `.agents/skills/cloudsharp-use-case-unit-tests/SKILL.md`와 `.claude/skills/cloudsharp-use-case-unit-tests/SKILL.md`에 같은 내용으로 유지한다.
