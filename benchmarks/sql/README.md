# sqlbench: SQL 실행 계획 벤치마크

CloudSharp 저장소 포트가 실제로 보내는 SQL을 PostgreSQL에서 측정한다. 스키마는 EF 모델로 만들고 데이터는 시나리오의 seed로 채운다. 쿼리 성능 검토, 인덱스 필요 여부 판단, 수정 전후 비교에 쓴다. 기능의 정확성은 통합 테스트가 맡고, 이 도구는 실행 계획과 비용만 본다. 하네스의 사용 절차는 [cloudsharp-sql-benchmark 스킬](../../.claude/skills/cloudsharp-sql-benchmark/SKILL.md)에 있다.

## 요구 사항

- Docker. 컨테이너 이름은 `cloudsharp-sqlbench`, 이미지는 테스트와 같은 `postgres:17-alpine`이다. 이미지는 `SQLBENCH_IMAGE`로 바꿀 수 있다.
- .NET 10 SDK

## 빠른 시작

```powershell
dotnet run --project benchmarks/sql -- list
dotnet run --project benchmarks/sql -- run folder-ports
dotnet run --project benchmarks/sql -- run folder-ports --case rp-33 --variant no-child-folder-index
dotnet run --project benchmarks/sql -- compare folder-ports
dotnet run --project benchmarks/sql -- sql folder-ports -c "EXPLAIN (ANALYZE, BUFFERS) SELECT count(*) FROM folders"
dotnet run --project benchmarks/sql -- db down
```

코드를 바꾸지 않았으면 `dotnet run`에 `--no-build`를 붙여 빌드를 건너뛴다. 전체 옵션은 `-- --help`로 본다.

| 명령 | 하는 일 |
|---|---|
| `list` | 시나리오의 케이스, 변형, 매개변수, 기대 조건을 보여 준다. |
| `run <scenario>` | 시나리오 DB를 준비(재사용)하고 케이스를 잰다. `--case`, `--variant`, `--all-variants`, `--runs`, `--warmup`, `--param`, `--reseed`, `--out`을 받는다. |
| `compare <scenario>` | 그 시나리오의 최근 두 실행을 비교한다. `compare <before> <after>`는 두 결과 폴더나 report.json을 비교한다. |
| `sql <scenario>` | 시나리오 DB에서 psql을 실행한다(`-c`, `-f`). EXPLAIN 탐색, 인덱스 시험, `pg_stats` 확인에 쓴다. |
| `schema` | EF 모델이 만드는 DDL을 출력한다. DB가 필요 없다. |
| `db status` / `db down` / `db prune` | 컨테이너와 DB 상태를 본다. 컨테이너를 지운다. 현재 지문에 맞지 않는 DB를 지운다. |

종료 코드는 0 성공, 1 오류(케이스·변형 오류 포함), 2 기대 조건 실패다. 진행 상황은 stderr, 요약은 stdout에 쓴다.

## 동작 방식

1. **컨테이너.** 처음 실행할 때 만들고, 실행 사이에 남겨 둔다.
   - `auto_explain`과 `pg_stat_statements`를 적재하고, 로그를 jsonlog로 쓴다.
   - 버리는 DB라서 `fsync`와 `full_page_writes`를 끈다. `jit`도 끈다. `synchronous_commit`은 켜 둔다. 비동기 커밋 직후에는 VACUUM이 visibility map을 채우지 못해, index-only scan이 heap을 읽는 것처럼 측정되기 때문이다.
   - 이미지나 설정이 바뀌면 컨테이너를 다시 만든다.
2. **시나리오 DB.** 이름은 `sb_<시나리오>_<지문>`이다. 지문은 EF DDL, seed 파일, 매개변수, 서버 설정으로 만든다.
   - 지문이 같으면 DB를 재사용하므로 몇 초면 된다.
   - 하나라도 바뀌면 DB를 새로 만든다. EF `EnsureCreated`, psql seed, `VACUUM (ANALYZE)` 순서로 진행하고, visibility map이 95% 미만인 테이블이 있으면 한 번 더 VACUUM한다.
   - 그래서 EF 설정에 인덱스를 추가하면, 다음 실행은 그 인덱스가 있는 새 DB에서 잰다.
3. **측정.** 측정 연결에서만 `auto_explain`이 켜져, 모든 문장의 실제 계획·파라미터·버퍼를 서버 로그에 남긴다.
   - 케이스는 워밍업 뒤 N번 반복하고, 반복마다 표시 문장으로 감싼다.
   - 서버 로그에서 표시 사이의 문장을 모아, 문장별 실행 시간 중앙값과 그 실행의 계획을 보고한다.
   - 계획 시간은 `pg_stat_statements`에서 Query Identifier로 찾는다.
   - EF, Dapper, 트리거 안의 문장(FK 확인 등)을 모두 잡고, 같은 문장을 두 번 실행하지 않는다.
4. **변형.** 기준선을 잰 뒤, DDL을 적용해 같은 케이스를 다시 재고 되돌린다. 되돌리지 못하면 다음 실행에서 DB를 다시 seed하도록 표시한다.
5. **결과.** `artifacts/sqlbench/<scenario>/<UTC 시각>/`에 남긴다. 이 폴더는 git이 무시한다.
   - `report.json`: 모든 수치와 스캔 목록
   - `summary.md`: stdout과 같은 요약
   - `schema.sql`: 측정한 DB의 DDL
   - `plans/<variant>/<case>.<n>.txt|json`: 문장별 텍스트 트리와 원본 계획

## 결과 읽기

| 항목 | 뜻 |
|---|---|
| exec ms | 서버 실행 시간 중앙값이다. `auto_explain`의 계측 비용이 들어 있다. |
| plan ms | 계획 시간 평균이다. Npgsql은 기본적으로 문장을 준비하지 않아서, 호출마다 계획 시간이 든다. |
| client ms | 도구에서 잰 호출 전체 시간이다. DI, EF, Docker 네트워크가 포함되므로 같은 실행의 변형끼리만 비교한다. |
| buffers hit/read | 중앙값 실행의 공유 버퍼 접근이다. 같은 데이터면 결정적이라 시간보다 믿을 만하다. 시간만 바뀌고 버퍼가 같으면 잡음이다. |
| indexes | 계획에 쓰인 인덱스다. |
| relations | 계획에 나온 테이블의 행 수, 크기, 모든 인덱스와 크기다(정의는 report.json에 있다). 쓰이지 않거나 겹치는 인덱스를 찾을 때 본다. |
| expectations | 시나리오가 고정한 조건이다. 하나라도 실패하면 종료 코드가 2다. |

플래그는 판단의 출발점이다. 계획 파일에서 어느 노드가 버퍼를 썼는지 확인한 뒤 결론을 낸다.

| 플래그 | 신호 | 흔한 대응 |
|---|---|---|
| `SEQ_SCAN_LARGE` | 1만 행 이상인 테이블을 순차 스캔한다. | 조건에 맞는 인덱스를 둔다. |
| `FILTER_WASTE` | 인덱스로 찾은 행 대부분을 필터에서 버린다. | 필터 열을 인덱스 키나 부분 인덱스 조건에 넣는다. |
| `LOOP_FANOUT` | 안쪽 스캔이 1,000번 넘게 반복된다. | 바깥 행 수를 줄이거나 조인 방식을 바꾼다. |
| `HEAP_FETCHES` | index-only scan이 heap을 읽는다. | seed 뒤 VACUUM 상태를 확인한다. 운영에서는 autovacuum 주기를 본다. |
| `TEMP_SPILL` | 정렬이나 해시가 디스크로 넘친다. | 정렬할 행을 줄이거나 `work_mem`을 검토한다. |
| `DUPLICATE_SUBPLAN` | 같은 서브쿼리가 여러 곳에서 각각 실행된다. | SELECT와 WHERE에 같은 식을 반복하지 않는다. |

## 목록 인덱스

[listing-indexes](Scenarios/ListingIndexes/ListingIndexesScenario.cs)는 RP-45·46·48의 조회 계약을 SQL로 재현한다. 포트 구현 전의 측정이며 API 지연 시간과 RP-47 검색은 측정하지 않는다.

```powershell
dotnet run --project benchmarks/sql -- run listing-indexes --variant without-listing-indexes
```

기준선은 EF 모델의 두 인덱스를 사용한다. 비교할 때는 두 인덱스를 제거하고 같은 데이터를 읽은 뒤 다시 만든다. RP-45·46은 `idx_entries_mount_parent_updated`, RP-48은 `idx_tags_space_status_created` 사용 여부와 공유 버퍼 접근 상한을 확인한다.

PostgreSQL 17.11에서 Space 하나에 항목 100만 건과 태그 1만 건을 넣고, 다른 Space에 항목 5만 건과 태그 1천 건을 추가했다. 한 페이지는 다음 항목을 포함해 101행이다. 워밍업 1회 뒤 5회 실행한 서버 시간 중앙값과 해당 실행의 공유 버퍼 hit/read를 비교했다.

| 조회 | 인덱스 추가 전 → 후 (ms) | 버퍼 hit/read 전 → 후 |
|---|---:|---:|
| RP-45 최상위 첫 페이지 | 6.147 → 0.487 | 1,361/0 → 511/0 |
| RP-45 파일 10만 개 폴더 첫 페이지 | 46.681 → 0.503 | 4,236/0 → 417/0 |
| RP-46 같은 폴더의 파일 중간 페이지 | 18.005 → 0.475 | 2,350/0 → 416/0 |
| RP-48 태그 첫 페이지 | 2.559 → 0.132 | 181/0 → 4/0 |
| RP-48 태그 중간 페이지 | 1.419 → 0.157 | 181/0 → 6/0 |

RP-45 최상위에서 `parent_folder_id IS NULL`만 두고 변경 시각과 PublicId로 정렬하면 PostgreSQL이 19,030행을 읽고 유형별로 정렬했다. 유형별 `ORDER BY` 맨 앞에 같은 방향의 `parent_folder_id`를 두면 결과 순서를 유지하면서 인덱스에서 한 페이지씩만 읽었다. RP-48 두 케이스의 `SEQ_SCAN_LARGE` 경고도 인덱스 추가 후 사라졌다. 콘텐츠 인덱스의 쓰기 비용은 별도 검증 대상이다.

## Tag 포트

[tag-ports](Scenarios/TagPorts/TagPortsScenario.cs)는 Tag reader(RP-48~52·54·57)와, Tag 테이블을 읽는 RP-38 태그 표시·RP-47 태그 조건을 실제 포트로 호출한다. Space 하나에 Tag 2만 개(ACTIVE 17,143개, 이름 순서는 heap 순서와 무관)를 넣었다. 98개 Space를 합치면 Tag는 12만 개이고, 파일 20만 개와 연결 96만 행(8%는 제거된 연결)이 있다.

```powershell
dotnet run --project benchmarks/sql -- run tag-ports
```

2026-12 검토에서 RP-48의 cursor 조건을 `a < x OR (a = x AND b < y)`에서 행 값 비교 `(a, b) < (x, y)`로 바꿨다([Tag Repository 기본값 4](../../docs/repositories/tag-repositories.md#저장소-기본값)). 펼친 조건은 인덱스 범위 조건이 되지 못했다. 그래서 Index Cond가 `space_id`·`status`에 그쳤고, cursor 앞의 행을 모두 heap에서 읽어 필터로 버렸다(8,552~16,286행). 행 값 비교는 그대로 Index Cond가 된다. `NAME`은 `ux_tags_space_name`에 비교 이름만 있으므로 PostgreSQL이 `normalized_name >= x`를 경계로 쓰고 행 전체를 다시 확인한다. 워밍업 1회 뒤 5회 실행한 서버 시간 중앙값과, 그 실행의 공유 버퍼 hit을 비교했다(read는 모두 0).

| 조회 (한 페이지 101행) | 변경 전 → 후 (ms) | 버퍼 전 → 후 |
|---|---:|---:|
| CREATED_AT 내림차순, 중간 페이지 | 3.183 → 0.205 | 1,289 → 18 |
| CREATED_AT 내림차순, 오래된 쪽 5% 지점 | 6.976 → 0.187 | 2,434 → 18 |
| CREATED_AT 오름차순, 중간 페이지 | 2.589 → 0.160 | 1,179 → 18 |
| NAME 오름차순, 중간 페이지 | 3.627 → 0.314 | 8,715 → 105 |
| NAME 내림차순, 중간 페이지 | 3.657 → 0.345 | 8,788 → 107 |

`NAME` 페이지의 105 버퍼는 행마다 heap을 한 번씩 읽어서 생기며 첫 페이지와 같다. `a <= x`를 중복으로 더하는 대안은 깊은 페이지에서 플래너가 Bitmap 스캔 뒤 정렬을 골라 118 버퍼였다.

같은 검토에서 `idx_tags_space_status_name`을 지운 변형을 쟀는데, 어떤 케이스의 계획과 버퍼도 바뀌지 않아 EF 모델에서 뺐다([기본값 5](../../docs/repositories/tag-repositories.md#저장소-기본값)). 활성 Tag의 이름 조회는 모두 부분 유일 인덱스 `ux_tags_space_name`을 쓴다. EF가 FK마다 만든 인덱스 5개도 reader는 쓰지 않는다(`no-ef-fk-indexes` 변형). 남길지는 writer와 삭제 흐름의 FK 확인을 구현할 때 정한다.

RP-38 태그 표시는 연결을 `ux_file_tags_file_tag_live`의 index-only scan으로 읽고(인접 파일 100개의 연결 436행에 7 버퍼), Tag를 Memoize 뒤 `pk_tags`로 3 버퍼씩 찾는다. 파일 100개 페이지가 1,033(인접)~1,255(흩어짐) 버퍼이며 대부분 Tag 조회다. 투영 열을 담은 `tags (id) INCLUDE (...) WHERE status = 'ACTIVE'` 커버링 인덱스는 1,033 → 1,034 버퍼로 줄이지 못해 두지 않았다. visibility map이 갱신되지 않아 연결을 heap에서 읽으면 1,330·1,698 버퍼가 된다.

### RP-47 태그 조건

2026-12 검토에서 RP-47 검색의 태그 조건을 바꿨다([Content Repository 기본값 4](../../docs/repositories/content-repositories.md#저장소-기본값)). 이전 조건은 항목마다 그 파일의 연결을 세는 상관 하위 쿼리였다. Mount의 모든 항목에서 `ux_tags_public_id`와 `ux_file_tags_file_tag_live`를 다시 찾았고, 태그로 파일을 모으는 `idx_file_tags_tag_mount_file`은 쓰지 않았다. 지금은 Tag 내부 ID를 먼저 읽고, 그 ID로 `idx_file_tags_tag_mount_file`을 읽어 모은 파일의 항목만 남긴다. 요청한 Tag가 하나라도 없으면 두 번째 쿼리를 보내지 않는다.

Mount 1(파일 15만 개)에서 50개를 읽었다. 워밍업 1회 뒤 5회 실행한 서버 시간 중앙값과 그 실행의 공유 버퍼 hit이며(read는 모두 0), 변경 후는 두 문장의 합이다.

| 검색 | 변경 전 → 후 (ms) | 버퍼 전 → 후 |
|---|---:|---:|
| 연결 19개인 Tag | 430.275 → 0.278 | 1,053,852 → 160 |
| 같은 Tag, Mount 2개(CT-04) | 595.041 → 0.294 | 1,407,544 → 184 |
| 연결 2.2만 개인 Tag | 535.07 → 42.976 | 1,164,287 → 4,182 |
| 두 Tag(2.2만·1.1만 개) | 722.48 → 23.035 | 1,693,056 → 13,097 |
| 검색어 `123`과 2.2만 개 Tag | 31.253 → 21.918 | 13,515 → 4,182 |
| 2.2만 개 Tag와 `DELETED` Tag(빈 페이지) | 587.387 → 0.03 | 1,225,863 → 5 |

Tag가 하나면 `HAVING` 없이 `link.tag_id = @tag_id`만 둔다. 다른 두 안은 psql로 쟀다.

- Tag 조인과 `GROUP BY`·`HAVING`을 한 문장에 두는 안은 `HAVING`을 통과할 행 수를 추정하지 못했다. 그래서 2.2만 개 Tag에서도 파일마다 항목을 따로 찾아 176,999 버퍼를 읽었다. 검색어와 함께 쓰면 이전 조건보다 많은 89,331 버퍼였다.
- Tag마다 `IN` 하위 쿼리를 두는 안은 두 Tag에서 5,156 버퍼로 가장 적었다. 하지만 Tag 10개에서 계획에만 32 ms가 들었다.

2.2만 개 Tag의 `SEQ_SCAN_LARGE`는 이 seed에서 Mount 1이 `directory_entries`의 75%라서 순차 스캔이 싸다고 본 계획이다. 해시 조인 뒤 정렬한 51행에만 `files`를 붙인다.

## Worker Job 포트

[worker-job-ports](Scenarios/WorkerJobPorts/WorkerJobPortsScenario.cs)는 실행 이력 포트 RP-58~63을 실제로 호출한다. 14일 보존 분량을 가정해 이벤트 40만 건을 그룹 5개가 받은 110만 행을 넣었다. PROCESSING은 700행(그중 70행은 만료)이고 FAILED·DEAD 행도 섞었다. 모든 문장이 유일 인덱스로 한 행을 찾으며 3~32 버퍼다.

```powershell
dotnet run --project benchmarks/sql -- run worker-job-ports --all-variants
dotnet run --project benchmarks/sql -- sql worker-job-ports -f benchmarks/sql/Scenarios/WorkerJobPorts/renew-hot-simulation.sql
```

2026-12 검토에서 만료 조회용 부분 인덱스 `(lease_expires_at, id) WHERE status = 'PROCESSING'`을 EF 모델에서 뺐다([Worker Job Repository](../../docs/repositories/worker-job-repositories.md#점유와-조건부-갱신)). RP-61 갱신은 `lease_expires_at`을 바꾼다. 이 열이 인덱스 키라서 갱신이 HOT update가 되지 못했고, 갱신할 때마다 새 행 버전을 해당 인덱스 5개에 모두 기록했다. 이 인덱스를 쓰던 곳은 운영 지표 "점유가 만료된 실행 수"뿐이다. 그 SQL은 `clock_timestamp()`를 써서 이 인덱스에서도 Index Cond가 되지 못하고 PROCESSING 행을 모두 읽었다. 지금은 `(status, completed_at)`으로 같은 행을 읽는다.

워밍업 1회 뒤 5회 실행한 서버 시간 중앙값과 그 실행의 공유 버퍼 hit이다(read는 모두 0). seed 직후에는 페이지가 꽉 차 있어 갱신한 새 버전이 다른 페이지로 간다. 그래서 갱신과 인계는 fillfactor 90으로 페이지에 자리를 준 두 변형(`spare-page-room`, `removed-lease-index`)끼리 비교했다.

| 케이스 | 인덱스 있음 → 없음 (버퍼) |
|---|---:|
| RP-61 갱신, 페이지에 자리 있음 | 27 → 6 |
| RP-60 인계, 페이지에 자리 있음 | 21 → 6 |
| RP-60 신규 등록 | 15 → 13 |
| 운영 지표: 만료된 점유 수 | 25~46 → 24 |

운영 지표는 두 계획 모두 PROCESSING 700행을 읽고 630행을 버린다. 인덱스가 있을 때는 index-only scan이 heap을 읽는 양이 visibility map 상태에 따라 달라 25~46 버퍼였다.

정상 상태는 [renew-hot-simulation.sql](Scenarios/WorkerJobPorts/renew-hot-simulation.sql)로 쟀다. 300라운드 동안 새 작업 20행을 넣고, 점유 중인 약 200행을 한 행씩 커밋하며 갱신하고, 가장 오래된 20행을 확정한다. 갱신은 모두 64,900회다.

| 구성 | HOT 비율 | heap | 인덱스 합계 |
|---|---:|---:|---:|
| fillfactor 100 (현재) | 99.9% | 1,768 kB | 1,512 kB |
| fillfactor 90 | 100.0% | 1,960 kB | 1,496 kB |
| fillfactor 100, 제거한 인덱스 | 0.0% | 2,304 kB | 3,360 kB |
| fillfactor 90, 제거한 인덱스 | 0.0% | 2,376 kB | 3,392 kB |

정상 상태에서는 pruning이 페이지에 자리를 만들므로 fillfactor를 낮추지 않았다. 확정(RP-62)과 격리 완료(RP-63)는 `status`를 바꾸므로 HOT update가 될 수 없다. 작업마다 한 번이라 그대로 둔다.

## Trash 포트

[trash-ports](Scenarios/TrashPorts/TrashPortsScenario.cs)는 TR-06이 부르는 RP-70~72를, 처리가 서로 다른 지점에서 멈춘 트리 8개로 잰다. FA-02의 포인터 갱신 RP-68도 함께 잰다. 트리 6개는 폴더 5,051개와 파일 25,000개로 이루어지고, 2개는 한 폴더에 파일 50,000개가 있다. 같은 Mount에 파일 5만 개와 작업 2만 건, 다른 Mount에 파일 10만 개를 더했다.

```powershell
dotnet run --project benchmarks/sql -- run trash-ports
```

2026-12 검토에서 RP-72의 영구 삭제 조건에 `lifecycle_status IN ('TRASHED', 'PURGING')`을 따로 적었다. 같은 뜻이 `OR` 안에만 있으면 플래너가 인덱스 조건으로 쓰지 못한다. 그래서 파일 5만 개 폴더의 80%를 지운 시점에 batch마다 이미 지운 40,000행을 읽고 버렸다. 고친 뒤 4.839ms·1,699버퍼가 0.460ms·413버퍼로 줄었고 다른 케이스는 그대로였다.

워밍업 1회 뒤 5회 실행한 서버 시간 중앙값과 그 실행의 공유 버퍼 hit이다(read는 모두 0). batch는 100개다.

| 조회 | ms | 버퍼 |
|---|---:|---:|
| RP-72 TRASH, 시작 직후 | 0.420 | 419 |
| RP-72 TRASH, 폴더 전부와 파일 절반 처리 | 4.462 | 8,307 |
| RP-72 TRASH, 남은 항목 없음(전체 순회) | 11.469 | 30,468 |
| RP-72 RESTORE, 폴더 전부와 파일 절반 처리 | 4.866 | 8,301 |
| RP-72 PURGE, 폴더 절반을 파일과 함께 처리 | 5.367 | 8,455 |
| RP-72 PURGE, 파일 전부와 폴더 절반 처리 | 0.910 | 887 |
| RP-72 TRASH, 한 폴더의 파일 5만 개 중 80% 처리 | 0.483 | 412 |
| RP-72 PURGE, 한 폴더의 파일 5만 개 중 80% 처리 | 0.504 | 413 |
| RP-70, 트리 밖의 끝나지 않은 작업 200건 | 0.666 | 1,704 |
| RP-71, 기다리는 작업 없음 | 0.038 | 3 |
| RP-68, 파일의 첫 메타데이터 결과 | 0.518 | 51 |

RP-72는 batch마다 루트부터 다시 내려가므로 비용이 열린 폴더 수에 비례하며, 폴더 하나에 약 6버퍼다. [cursor를 쓰지 않는 이유](../../docs/repositories/trash-repositories.md#남은-항목)

## Trash 수명 주기 포트

[trash-lifecycle-ports](Scenarios/TrashLifecyclePorts/TrashLifecyclePortsScenario.cs)는 휴지통 조회·감사·보존 정리 포트 RP-73~81과 TR-09의 공유 링크 정리를 잰다. 매일 파일 500개와 100개짜리 폴더 25개가 휴지통에 들어가고 같은 양이 영구 삭제되는 상태가 31일 쌓였다고 가정했다. 항목은 모두 74만 개이고 작업은 2.8만 건, 공유 링크는 10만 개다. Mount 1에 휴지통 루트 6,541개가 있고, Mount 2의 휴지통에는 파일 5만 개짜리 폴더가 하나 있다.

```powershell
dotnet run --project benchmarks/sql -- run trash-lifecycle-ports
```

2026-12 검토에서 세 가지를 바꿨다([Trash Repository](../../docs/repositories/trash-repositories.md#실패-작업과-휴지통-목록)). 워밍업 1회 뒤 3회 실행한 서버 시간 중앙값과 그 실행의 공유 버퍼 hit이다(read는 모두 0).

| 조회 | 변경 전 → 후 (ms) | 버퍼 전 → 후 |
|---|---:|---:|
| RP-76 기본 정렬 첫 페이지, 루트 6,541개 | 44.698 → 26.093 | 59,726 → 12,259 |
| RP-76 기본 정렬 중간 페이지 | 34.169 → 23.923 | 32,699 → 12,310 |
| RP-76 `NAME` | 44.428 → 26.131 | 59,726 → 12,259 |
| RP-76 `SIZE` | 45.193 → 36.175 | 59,726 → 37,929 |
| RP-76 폴더만 | 10.819 → 10.147 | 4,136 → 1,949 |
| RP-76 5만 개짜리 폴더가 있는 Mount | 1.344 → 0.431 | 784 → 903 |
| RP-76 루트가 약 100개인 Mount | 3.799 → 0.847 | 5,029 → 821 |
| RP-77 만료 루트 525개 | 43.587 → 18.804 | 29,974 → 1,959 |
| RP-77 만료 없음 | 33.901 → 5.991 | 28,907 → 545 |
| TR-09 하루치 링크 정리 | 19.094 → 2.645 | 3,240 → 6,628 |

- **RP-76.** 이전에는 정렬하기 전에 모든 루트에 부모와 `files`를 조인했다. 지금은 SELECT 절의 하위 조회로 두어 `LIMIT` 뒤에 한 페이지 분만 읽는다. Space 조건은 항목에서 작업으로 옮겼다. 항목의 `mount_id`와 `space_id`를 함께 거르면 플래너가 두 조건을 독립으로 보고 행 수를 너무 적게 추정해, 작은 Mount에서 모든 항목을 읽었다. 같은 형태의 SQL이 통계에 따라 작업마다 항목을 찾는 계획(3.1만 버퍼, 15ms)이 되기도 해서 기대 상한을 3.5만으로 두었다.
- **RP-77.** 부분 인덱스 `idx_entries_trashed_at`을 더했다. `no-trashed-at-index` 변형으로 비교한다. 파일 1,000개를 휴지통으로 옮기는 갱신은 38,135버퍼에서 38,576버퍼로 1.2% 늘었다. 남은 545버퍼는 대부분 `trash_operations` 순차 스캔이다.
- **공유 링크.** 파일 대상과 폴더 대상을 두 문장으로 나눴다. 버퍼는 늘었지만 정리할 항목 수에 비례하며, 전체 링크 10만 개를 읽지 않는다.

정리 포트 RP-80·81은 바꾸지 않았다.

| 정리 | 하루치 | 밀린 11일치 |
|---|---:|---:|
| RP-80 완료 작업 | 0.27초 | 1.28초 |
| RP-81 영구 삭제 항목 | 3,000개 0.71초 | 33,000개 8.18초 |

- **RP-80.** 대상 작업 ID를 먼저 읽고 그 ID로 갱신·삭제하는 안은 하루치 버퍼를 27% 줄였지만 밀린 11일치에서는 차이가 없었다. 비용 대부분은 `PURGED` 항목의 `trash_operation_id`를 비우면서 인덱스를 갱신하는 데 든다.
- **RP-81.** 약 90%가 지우는 행마다 도는 외래 키 확인이다. 종속 행 삭제를 한 문장으로 합친 안은 9%만 빨라져 쓰지 않았다. 한 번에 지우는 건수의 한도는 두지 않기로 했다.
- 외래 키 확인은 행마다 문장 하나라서 정리 케이스에서는 남기지 않는다. 걸린 시간은 `plans/`에 있는 원본 계획 JSON의 `Triggers`에서 본다.

## Share Link 포트

[share-link-ports](Scenarios/ShareLinkPorts/ShareLinkPortsScenario.cs)는 공유 링크 포트 RP-82~94를 잰다. 링크 20만 개가 1년에 걸쳐 쌓였고, 끝난 링크는 90일 동안 남아 있다고 가정했다. Mount 1에 링크 2만 개, 보통 Mount에 약 1,800개, Mount 2에 200개가 있다.

```powershell
dotnet run --project benchmarks/sql -- run share-link-ports
```

2026-12 검토에서 RP-83 목록을 유효 상태마다 한 페이지씩 읽어 합치도록 바꿨다([Share Link Repository 기본값 2](../../docs/repositories/share-link-repositories.md#저장소-기본값)). 이전에는 상태 조건을 `OR`로 묶고 먼저 조인해서, 한 페이지를 만들 때마다 Mount의 링크를 모두 읽고 정렬했다. 새 인덱스는 더하지 않았다. 워밍업 1회 뒤 5회 실행한 서버 시간 중앙값과 그 실행의 공유 버퍼 hit이다(read는 모두 0).

| RP-83 조회 | 변경 전 → 후 (ms) | 버퍼 전 → 후 |
|---|---:|---:|
| 링크 2만 개 Mount, 기본 상태 첫 페이지 | 18.851 → 0.819 | 6,371 → 457 |
| 같은 Mount, 중간 페이지 | 15.257 → 0.804 | 6,508 → 478 |
| 같은 Mount, 오래된 순 | 16.420 → 0.774 | 6,519 → 474 |
| 같은 Mount, 모든 상태 | 19.071 → 2.730 | 6,521 → 632 |
| 같은 Mount, `EXPIRED` | 14.533 → 2.062 | 6,500 → 599 |
| 같은 Mount, 파일 하나의 링크 | 8.412 → 1.397 | 6,314 → 259 |
| 같은 Mount, 생성자 한 명 | 1.791 → 2.760 | 402 → 575 |
| 같은 Mount, `REVOKED` | 0.847 → 0.772 | 311 → 366 |
| 링크 약 1,800개 Mount, 첫 페이지 | 23.150 → 0.765 | 2,980 → 498 |
| 링크 200개 Mount, 첫 페이지 | 1.665 → 0.738 | 1,150 → 479 |

생성자 조건은 상태마다 인덱스를 따로 읽어 조금 늘었다. `(mount_id, created_at, public_id)` 인덱스만 더하는 안은 바꾸기 전 쿼리에서 첫 페이지를 196버퍼로 줄였지만, 중간 페이지는 3,576버퍼였고 파일 조건과 작은 Mount는 그대로였다.

RP-92는 SQL이 아니라 EF의 변경 감지가 느렸다. 링크를 등록할 때마다 추적 중인 모든 행을 다시 비교해서, 폐기 단계가 링크 100개에 41ms, 300개에 193ms, 1,000개에 1,907ms 걸렸다. 폐기하는 동안 자동 감지를 끈 뒤 22ms, 21ms, 62ms가 됐다. `auto_explain`이 없는 연결에서 따로 잰 5회 중앙값이며, 이 시나리오의 client ms로는 비교하지 않는다. 통합 테스트 RP-92-DB-04가 비교 횟수를 고정한다.

나머지 포트는 바꾸지 않았다.

- **RP-93.** 전체 링크를 읽어 약 30ms, 6,825버퍼다. `revoked-at-index` 변형으로 하루치가 1.2ms, 1,064버퍼가 되지만, 주기 정리 작업이라 폐기할 때마다 드는 쓰기 비용을 더하지 않았다.
- **RP-91.** 평소 1ms, 267버퍼다. 30일 동안 처리하지 못하면 13ms, 5,242버퍼다.
- **RP-86·87.** 실행은 0.3ms인데 계획에 약 4ms가 든다. 문장을 준비해 두면 줄어든다.

## File Analysis 포트

[file-analysis-ports](Scenarios/FileAnalysisPorts/FileAnalysisPortsScenario.cs)는 실패 목록 RP-104·105와, 실행을 끝내는 갱신을 잰다. 파일 20만 개에 분석 실행 약 64만 행이 있다. Mount 1에 파일 절반이 있고, Mount 2는 실행기 장애로 최신 실행의 20%가 실패했으며, Mount 3은 모든 파일의 `METADATA`를 여러 번 재시도해 실패 행이 거의 다 가려진다.

```powershell
dotnet run --project benchmarks/sql -- run file-analysis-ports --all-variants
dotnet run --project benchmarks/sql -- run file-analysis-ports --all-variants --param failure_permille=1
dotnet run --project benchmarks/sql -- run file-analysis-ports --all-variants --param history=15
```

2026-12 검토에서 관리자용 부분 인덱스 `idx_file_analyses_failed_admin`만 EF 모델에 넣었다([File Analysis Repository 기본값 3](../../docs/repositories/file-analysis-repositories.md#저장소-기본값)). 워밍업 1회 뒤 3회 실행한 서버 시간 중앙값과 그 실행의 공유 버퍼(hit+read)다. 최신 실행의 1%가 실패하고 재시도 이력이 5회인 기본 구성이다.

| 조회 (한 페이지 51행) | 인덱스 없음 | Mount용만 | 관리자용만 (채택) | 둘 다 |
|---|---:|---:|---:|---:|
| RP-105 첫 페이지 | 100.94 ms · 21,329 | 106.04 · 21,507 | 2.62 · 6,096 | 2.69 · 6,096 |
| RP-105 가운데 | 83.11 · 19,379 | 59.08 · 11,751 | 1.93 · 4,163 | 1.99 · 4,163 |
| RP-105 오래된 쪽 5% | 47.59 · 19,500 | 17.19 · 5,904 | 2.00 · 4,289 | 2.00 · 4,289 |
| RP-105 유형 필터, 첫 페이지 | 41.59 · 16,762 | 38.83 · 16,940 | 1.51 · 1,698 | 1.26 · 1,698 |
| RP-105 유형 필터, 가운데 | 47.30 · 16,663 | 22.59 · 9,035 | 1.82 · 1,700 | 1.41 · 1,700 |
| RP-104 Mount 1, 첫 페이지 | 16.18 · 7,680 | 1.40 · 2,661 | 2.29 · 2,911 | 2.13 · 2,911 |
| RP-104 Mount 1, 가운데 | 12.79 · 7,139 | 1.31 · 2,051 | 1.70 · 2,267 | 1.68 · 2,267 |
| RP-104 Mount 1, 유형 필터 | 9.79 · 3,240 | 1.66 · 2,226 | 4.08 · 3,070 | 4.22 · 3,070 |
| RP-104 장애 Mount, 첫 페이지 | 19.85 · 5,252 | 0.89 · 1,494 | 1.09 · 1,578 | 0.97 · 1,578 |
| RP-104 장애 Mount, 가운데 | 17.51 · 4,881 | 0.60 · 1,113 | 12.29 · 3,620 | 0.61 · 1,113 |
| RP-104 재시도 이력 Mount | 297.57 · 708,379 | 285.00 · 709,376 | 296.79 · 716,424 | 308.64 · 716,424 |
| RP-104 파일 2%인 Mount | 5.38 · 4,153 | 4.99 · 4,149 | 5.48 · 4,242 | 5.30 · 4,149 |
| 실행 1건을 `FAILED`로 (RP-100과 저장) | 43~50 버퍼 | 46 | 46 | 49 |
| 실행 1,000건을 `FAILED`로 | 50,139 버퍼 | 52,943 | 53,072 | 56,440 |
| 실행 1,000건을 `COMPLETED`로 | 50,454 버퍼 | 50,331 | 50,034 | 50,439 |

실패율과 이력을 바꿔도 결론은 같았다.

| RP-105 첫 페이지 | 인덱스 없음 → 채택 (ms) | 버퍼 |
|---|---:|---:|
| 실패율 0.1% | 106.94 → 3.45 | 22,689 → 7,607 |
| 실패율 10% | 203.41 → 2.32 | 21,879 → 1,920 |
| 재시도 이력 15회 | 261.12 → 6.24 | 29,606 → 7,282 |

- **관리자용은 넣는다.** 인덱스가 없으면 페이지마다 `file_analyses` 전체를 순차 스캔하고 정렬이 디스크로 넘쳐, 비용이 전체 실행 수에 비례한다. 쓰기는 `FAILED`·`PARTIAL`로 끝낼 때만 실행마다 약 3버퍼(6%) 늘고 `COMPLETED`는 그대로다. 실행을 끝내는 갱신은 `status`가 다른 인덱스의 키라서 원래도 HOT update가 아니다. 크기는 실패 15만 행에 6.4 MB로, `idx_file_analyses_pending`(45 MB)의 1/7이다.
- **Mount용은 넣지 않는다.** 관리자용이 있으면 큰 Mount의 RP-104도 그 인덱스로 빨라지고, Mount용을 더해도 플래너는 대부분 관리자용을 고른다. 뚜렷한 차이는 장애 Mount의 가운데 페이지(12.29 → 0.61 ms)뿐이고 작은 Mount는 기존 `idx_file_analyses_mount_type_status`를 쓴다. 실패마다 약 3버퍼를 더 쓸 만한 이득이 아니다.
- **느려지는 경우.** 큰 Mount에 실패가 드물고(0.1%) 유형으로 거르면 플래너가 관리자용을 골라 가려진 실패를 지나가느라 12.88 → 32.05 ms가 된다. Mount용을 함께 두어도 같은 계획이라 해결되지 않는다.
- **재시도 이력.** Mount 3은 인덱스와 관계없이 약 0.3초, 이력 15회면 0.7~0.9초다. 볼 수 있는 실패가 한 페이지보다 적어 가려진 실패 10만~30만 행마다 `NOT EXISTS`를 확인하기 때문이다. 파일 2만 개를 모두 손으로 여러 번 재시도한 경우라 그대로 둔다.
- **cursor.** `a < x OR (a = x AND b < y)`는 인덱스 범위 조건이 되지 못해, 관리자용 인덱스가 있어도 RP-105 가운데 페이지가 약 17 ms였다. RP-48처럼 행 값 비교로 바꿔 약 2 ms가 됐다.

## 시나리오 작성

`Scenarios/<Name>/`에 `<Name>Scenario.cs`와 `seed.sql`을 둔다. `SqlBenchScenario`를 상속하고 매개변수 없는 생성자를 두면 자동으로 등록된다. [FolderPortsScenario](Scenarios/FolderPorts/FolderPortsScenario.cs)가 예시다.

```csharp
internal sealed class TagPortsScenario : SqlBenchScenario
{
    public override string Name => "tag-ports";
    public override string Description => "Tag ports on a Space with 500 tags and 200k tagged files.";
    public override string SeedFile => "Scenarios/TagPorts/seed.sql";
    public override IReadOnlyDictionary<string, string> DefaultParameters { get; } =
        new Dictionary<string, string> { ["tags"] = "500" };

    public override void Define(ScenarioBuilder builder, ScenarioParameters parameters)
    {
        // 실제 포트 호출. FluentResults 실패는 케이스 오류가 된다.
        builder.Port("tg-01-list", "TG-01 tag list, first page",
                (services, ct) => services.GetRequiredService<ITagListReader>().ReadAsync(/* ... */, ct))
            .ExpectIndex("ux_tags_space_name")
            .ExpectMaxSharedBuffers(5_000);

        // 활성 트랜잭션이 필요한 잠금·쓰기 포트. 측정 뒤 롤백하므로 반복 사이에 데이터가 바뀌지 않는다.
        builder.PortInRollbackTransaction("tg-07-replace", "TG-07 replace file tags",
            (services, ct) => /* ... */ Task.CompletedTask);

        // 대안 SQL. 쿼리 재작성의 효과를 운영 코드를 바꾸기 전에 잰다.
        builder.Sql("tg-01-alternative", "TG-01 rewritten with a lateral join",
            "SELECT ... WHERE space_id = @space", new Dictionary<string, object?> { ["space"] = 1L });

        // 인덱스 실험. revert는 seed 직후 상태로 되돌려야 한다.
        builder.Variant("with-tag-name-index", "add a (space_id, normalized_name) index on tags",
            apply: "CREATE INDEX tmp_tags_name ON tags USING btree (space_id, normalized_name);",
            revert: "DROP INDEX tmp_tags_name;");
    }
}
```

기대 조건은 `ExpectIndex`, `ExpectNoSeqScan`, `ExpectMaxSharedBuffers`, `ExpectStatementCount`, `ExpectMaxExecutionMs`가 있다. 시간은 흔들리므로 버퍼 상한을 먼저 쓴다. 측정용 서비스가 더 필요하면 `ConfigureServices`를 재정의한다.

seed 규칙은 다음과 같다.

- psql로 실행하며, 오류가 나면 멈춘다(`ON_ERROR_STOP`). 매개변수는 `:name`으로 참조한다. 따옴표와 `$$` 안에서는 치환되지 않는다.
- 스키마는 EF가 만들므로 seed는 데이터만 넣는다. VACUUM ANALYZE는 도구가 한다.
- 케이스가 참조하는 ID는 고정값으로 넣고, PublicId는 결정적으로 만든다. 예: `('00000000-0000-7000-8000-' || lpad(to_hex(id), 12, '0'))::uuid`
- identity 열에 ID를 직접 넣었다면, 이후 생성 ID와 겹치지 않게 `setval`로 시퀀스를 옮긴다.
- 운영에서 예상하는 분포를 흉내 낸다. 큰 폴더, 깊은 트리, 여러 상태, 다른 Mount·Space를 섞는다. 테이블이 작으면 플래너가 순차 스캔을 고르므로 수십만 행 규모로 만든다.

## 주의

- `fsync` 등 측정용 설정 때문에 쓰기 시간은 운영보다 짧다. 쓰기 포트는 버퍼와 계획으로 판단한다.
- 부분 인덱스를 쓰려면 쿼리에 같은 조건이 리터럴로 있어야 한다.
- 이 도구는 자체 컨테이너에만 접속한다. 운영 DB나 공유 DB에 연결하는 기능은 없다.
- 컨테이너를 남겨 두면 다음 실행이 seed 없이 바로 시작한다. 검토가 끝나면 `db down`으로 지운다.
