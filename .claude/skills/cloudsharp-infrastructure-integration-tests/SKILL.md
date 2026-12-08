---
name: cloudsharp-infrastructure-integration-tests
description: >
  CloudSharp Infrastructure 포트가 PostgreSQL, Redis 등 실제 외부 시스템에서 보장해야 하는
  동작을 정의하거나 검토할 때 docs/tests/infrastructure에 YAML 통합 테스트 명세를 작성한다.
---

# CloudSharp Infrastructure 통합 테스트 명세

## 계약 확인

- `docs/use-cases/`의 대상 유즈케이스 설계 문서에서 포트가 필요한 조건과 기대 동작을 확인한다. `src/CloudSharp.Core/Abstractions/`의 포트 인터페이스에서 메서드, 입력·결과, 저장·트랜잭션 책임을 확인한다. 저장 형식, 제약, 만료 등 공급자 세부 계약은 관련 `docs/repositories/`와 공급자 설계 문서를 참고한다.
- 기존 명세가 있으면 같은 회귀를 다루는 케이스를 보강한다. 문서와 인터페이스만으로 계약을 판단하기 어려울 때 어댑터나 기존 테스트에서 관련 부분만 읽는다. 설계와 코드가 다르면 명세에 적용한 근거를 남기고, 기대 결과를 결정할 수 없는 사항은 해당 계약의 `open_questions`에 기록한다.

## YAML 명세 작성

산출물은 `docs/tests/infrastructure/<기능>-integration-test-cases.yaml`의 명세로 한정한다. 계약마다 공급자와 포트 메서드, 설계 문서와 인터페이스의 저장소 루트 기준 경로를 적는다. 유즈케이스 ID가 있으면 함께 기록한다. 케이스마다 고유 `id`, 외부 시스템의 초기 상태인 `given`, 포트 호출과 순서인 `when`, 반환 결과와 관찰할 실제 상태인 `then`을 짧게 적는다. 기존 케이스를 갱신할 때는 ID를 유지한다.

```yaml
contracts:
  - entrypoint: ISpaceRepository.UpdateAsync
    provider: PostgreSQL
    use_case: SP-04
    source: docs/use-cases/space-use-cases.md
    interface: src/CloudSharp.Core/Abstractions/Persistence/Spaces/ISpaceRepository.cs
    cases:
      - id: SP-04-DB-01
        given: 첫 scope에서 버전 5의 Space를 읽은 뒤 다른 scope가 이름을 바꿔 버전 6으로 커밋한다.
        when: 첫 scope에서 expectedVersion을 5로 지정해 이름 변경을 등록하고 IUnitOfWork.SaveChangesAsync를 호출한다.
        then:
          - 변경 등록은 성공하고 저장은 PRECONDITION_FAILED를 반환한다.
          - 새 scope에서 버전 6과 먼저 커밋한 이름이 조회된다.
```

## 시나리오 선택과 검토

- 실제 공급자에서 드러나는 회귀마다 대표 케이스를 고른다. 조회·매핑, DB 제약·정렬·커서, 동시성, Redis TTL·원자성 중 대상 계약에 해당하는 동작을 적는다.
- 케이스별로 격리된 외부 상태를 전제로 하고, 경합은 독립 scope의 호출 순서로 나타낸다. Redis 만료는 서버 시각과 TTL 허용 범위를 적는다. 스키마 마이그레이션이 계약이면 실제 마이그레이션을 적용한 DB를 전제로 한다.
- 저장·롤백 후에는 새 scope나 독립 연결로 상태를 확인하도록 적는다. 같은 매핑이 오류를 가릴 수 있으면 직접 관찰할 DB 컬럼 값이나 Redis 키·TTL을 적는다.

설치된 YAML 파서가 있으면 구문을 확인한다. 케이스 ID 중복과 계약에 맞는 기대 결과를 점검한 뒤 저장 경로, 케이스 수, 미결 사항을 보고한다.

이 스킬은 `.agents/skills/cloudsharp-infrastructure-integration-tests/SKILL.md`와 `.claude/skills/cloudsharp-infrastructure-integration-tests/SKILL.md`에 같은 내용으로 유지한다.
