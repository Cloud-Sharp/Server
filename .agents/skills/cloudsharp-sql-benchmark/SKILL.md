---
name: cloudsharp-sql-benchmark
description: >
  CloudSharp 저장소 포트의 SQL 성능을 검토하거나 인덱스 추가·삭제, 쿼리 재작성이 필요한지 판단할 때 사용한다.
  benchmarks/sql 도구(sqlbench)로 EF 스키마와 seed 데이터가 있는 PostgreSQL 컨테이너에서 포트가 실제로 보내는 SQL의
  실행 계획, 버퍼, 계획 시간을 재고 변경안을 기준선과 비교한다. 기능 정확성 검증은 통합 테스트 스킬의 대상이다.
---

# CloudSharp SQL 성능 검토

도구 설명과 시나리오 작성법은 [benchmarks/sql/README.md](../../../benchmarks/sql/README.md)에 있다. 명령은 저장소 루트에서 `dotnet run --project benchmarks/sql -- <command>`로 실행한다. 코드를 바꾸지 않았으면 `--no-build`를 붙인다.

## 절차

1. **대상 확인.** 대상 포트, 호출하는 유즈케이스, 예상 데이터 규모와 분포를 정한다.
   - `docs/repositories/`의 포트 계약과 `.llm/database/`의 인덱스 설계를 읽는다.
   - 잠금 안에서 실행되는 쿼리인지도 확인한다.
2. **시나리오 준비.** `list`로 기존 시나리오를 본다.
   - 맞는 시나리오가 있으면 케이스를 더하고, 없으면 README의 "시나리오 작성"대로 새로 만든다.
   - seed는 운영 분포를 흉내 낸다. 큰 폴더, 깊은 트리, 여러 상태, 다른 Mount·Space 노이즈를 넣는다.
3. **기준선 측정.** `run <scenario>`로 잰다.
   - 첫 실행은 seed 때문에 몇 분 걸린다. 그 뒤로는 같은 DB를 재사용한다.
   - EF 설정이나 seed를 바꾸면 DB를 새로 만든다.
4. **읽기.** stdout 요약에서 버퍼가 크거나 flags가 붙은 케이스를 고르고, 그 계획 파일 `plans/<variant>/<case>.<n>.txt`를 연다.
   - 결론은 시간보다 버퍼, loops, 필터로 버린 행으로 낸다.
5. **개선안 검증.** 운영 코드를 바꾸기 전에 확인한다.
   - **인덱스:** 시나리오에 `Variant(apply, revert)`를 더하고 `--variant <name>`으로 기준선과 비교한다.
   - **쿼리 재작성:** `builder.Sql(...)` 케이스로 대안 SQL을 잰다. 부분 인덱스가 필요하면 Variant와 함께 잰다.
   - **그 밖의 탐색:** `sql <scenario> -c "EXPLAIN (ANALYZE, BUFFERS) ..."`, `schema`(EF가 만든 인덱스 확인)를 쓴다.
6. **보고.** 사용자에게 수치로 보고한다.
   - 케이스별 exec ms, buffers hit/read, 쓰인 인덱스, flags를 적고, 개선안은 전후를 비교한다.
   - 측정 조건(데이터 규모, 실행 횟수)을 함께 적는다.
   - 새 인덱스와 쿼리 변경은 제안으로 표시한다. 사용자가 정하면 설계 문서(`.llm/database/`, `docs/repositories/`)를 먼저 고친 뒤 코드를 바꾼다.
7. **확정.** 코드를 바꾼 뒤 `run`을 다시 하고 `compare <scenario>`로 전후를 확인한다.
   - 확정한 동작은 `ExpectIndex`, `ExpectMaxSharedBuffers`로 시나리오에 고정한다.
   - 종료 코드 2는 기대 조건 실패, 1은 오류다.
8. **정리.** 검토가 끝나면 `db down`으로 컨테이너를 지운다. 사용자가 이어서 쓸 계획이면 남긴다.

## 판단 기준

- 같은 데이터에서 버퍼는 결정적이다. 버퍼가 같고 exec ms만 30% 안에서 움직이면 잡음이다.
- 작은 테이블의 순차 스캔은 정상이다. `SEQ_SCAN_LARGE`는 1만 행 이상에서만 붙는다.
- 부분 인덱스는 쿼리에 같은 조건이 리터럴로 있어야 쓰인다. 인덱스만 추가하고 쿼리를 그대로 두면 플래너가 고르지 않는다.
- Mount 배타 잠금 같은 잠금 안의 쿼리는 지연이 다른 쓰기를 막는다. 그래서 같은 비용이라도 더 엄격하게 본다.
- EF는 FK마다 인덱스를 자동으로 만들 수 있다. 설계에 없는 인덱스는 report의 relations나 `schema`로 확인한다.
- 플래그는 출발점이다. 어느 노드가 비용을 냈는지 계획 파일로 확인한 뒤 원인을 말한다.

## 하지 않는 일

- 운영 DB나 공유 DB에 연결하지 않는다. 도구는 자체 컨테이너만 쓴다.
- 측정하지 않은 수치를 보고하지 않는다. 실행하지 못했으면 못 했다고 말한다.
- 결과 폴더 `artifacts/sqlbench/`를 커밋하지 않는다.

이 스킬은 `.agents/skills/cloudsharp-sql-benchmark/SKILL.md`와 `.claude/skills/cloudsharp-sql-benchmark/SKILL.md`에 같은 내용으로 유지한다.
