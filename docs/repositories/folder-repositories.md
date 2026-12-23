# Folder Repository

Folder 유즈케이스(FD-02·04·05)에 필요한 PostgreSQL 저장소 계약이다. 콘텐츠 트리 잠금, 폴더 조회, 조상 사슬과 하위 높이 확인, 이름 점유 확인, 폴더 변경 등록을 다룬다. 잠금(RP-29)과 이름 확인(RP-34)은 파일과 폴더를 하나의 트리로 다루는 `Contents/` 포트다. 검색과 휴지통 목록이 쓰는 일괄 사슬 조회(RP-32)도 Folder 포트라서 이 문서에 둔다. File·Content·Share·Tag·Trash 유즈케이스도 이 문서의 포트를 같은 계약으로 쓰며, 유즈케이스별 호출 경로는 [저장소 계약](#저장소-계약) 표에 있다. [Folder 유즈케이스](../use-cases/folder-use-cases.md#core-구현-계약) · [콘텐츠 테이블](../../.llm/database/content.md) · [공통 Repository 계약](persistence-repositories.md#공통-계약)

Core 포트와 이를 쓰는 유즈케이스는 이미 있다. Infrastructure에 RP-29~35를 구현했고 DI에 등록했다.

## 유즈케이스별 포트

| 유즈케이스 | 트랜잭션·잠금 | 포트 호출 순서 |
|---|---|---|
| FD-02 상세 | 없음 | RP-30 → 부모가 있으면 부모로 RP-31 |
| FD-04 생성 | RP-29 공유 | RP-29 → RP-12 → 부모 폴더를 지정했으면 부모로 RP-30·31 → RP-34 → RP-35 `AddAsync` → 저장 |
| FD-05 변경 | 부모를 보내면 RP-29 배타, 아니면 공유 | RP-29 → RP-12 → 대상으로 RP-30·31 → 목적지 폴더를 보냈으면 목적지로 RP-30·31, 현재 부모가 아니면 RP-33 → 이름이나 위치가 바뀌면 RP-34 → RP-35 `UpdateAsync` → 저장 |

RP-12는 기존 [ISpaceAuthorizationReader](../../src/CloudSharp.Core/Abstractions/Persistence/Spaces/ISpaceAuthorizationReader.cs)로, 잠근 뒤 Space 상태를 다시 읽는다. [Space Repository](space-repositories.md#저장소-계약) 쓰기는 `ITransactionExecutor` 안에서 실행하고 `IUnitOfWork`로 저장한다.

## 저장소 계약

| ID    | 작업·Core 포트                                                                                                                           | 주요 호출 경로·입력                                                                                       | 결과와 계약                                                                                                                                                                                                                                                                                  | 현황  |
| ----- | ------------------------------------------------------------------------------------------------------------------------------------ | ------------------------------------------------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | --- |
| RP-29 | Mount 트리 잠금 · [IContentTreeLock](../../src/CloudSharp.Core/Abstractions/Persistence/Contents/IContentTreeLock.cs)                    | FD-04·05, FL-02, FA-06(연결 후속), SH-02·04·06, TG-07, TR-02~04·07 · 쓰기 트랜잭션, Mount 내부 ID, 공유·배타 모드                 | [ContentTreeLock](../../src/CloudSharp.Infrastructure/Persistence/Repositories/Contents/ContentTreeLock.cs)가 Dapper로 현재 트랜잭션에서 `mounts` 행을 잠근다. 공유 모드는 `FOR SHARE`, 배타 모드는 `FOR NO KEY UPDATE`를 쓴다. 잠금을 얻은 뒤의 `space_id`와 `status`를 `ContentTreeMountSnapshot`으로 반환하며, 행이 없으면 `null`이다. | 구현  |
| RP-30 | 폴더 조회 · [IFolderReader](../../src/CloudSharp.Core/Abstractions/Persistence/Folders/IFolderReader.cs)                                 | FD-02·04·05, CT-02, FL-02, SH-02·09, TR-02~04·06·07 · Mount 내부 ID, 폴더 PublicId                    | 같은 Mount의 `directory_entries`와 `folders`를 읽는다. `Folder`와 부모 PublicId(최상위는 `null`)를 `FolderReadSnapshot`으로 반환한다. 없는 PublicId, 다른 Mount의 폴더, 파일 PublicId는 `null`이다. `PURGING`·`PURGED` 폴더도 반환하며, 공개 여부는 UseCase가 판단한다.                                                                    | 구현  |
| RP-31 | 조상 사슬 조회 · [IFolderAncestryReader](../../src/CloudSharp.Core/Abstractions/Persistence/Folders/IFolderAncestryReader.cs)              | FD-02·04·05, FL-01·02, SH-02·09, TG-07, TR-02~04·07 · Mount 내부 ID, 폴더 내부 ID                       | 폴더 자신부터 부모를 따라 최상위 폴더까지 `FolderAncestor`(내부 ID, PublicId, 표시 이름, 상태)를 차례로 반환한다. 상태로 거르지 않는다. 폴더가 지정 Mount에 없으면 빈 목록이며, UseCase가 404로 처리한다. 사슬이 100개 안에서 최상위 폴더로 끝나지 않으면 `InvalidOperationException`을 던진다.                                                                               | 구현  |
| RP-32 | 조상 사슬 일괄 조회 · [IFolderAncestryBatchReader](../../src/CloudSharp.Core/Abstractions/Persistence/Folders/IFolderAncestryBatchReader.cs) | CT-03·04, TR-01 · Space 내부 ID, 폴더 내부 ID 집합                                                        | 요청한 폴더 내부 ID를 키로, RP-31과 같은 순서의 사슬을 한 번의 조회로 반환한다. 여러 사슬이 함께 가진 조상은 한 번만 읽는다. Space에 없는 폴더는 결과에서 빠지며, UseCase가 404로 처리한다. 사슬 하나라도 100개 안에서 끝나지 않으면 RP-31과 같이 예외를 던진다.                                                                                                                   | 구현  |
| RP-33 | 하위 높이 확인 · [IFolderHeightReader](../../src/CloudSharp.Core/Abstractions/Persistence/Folders/IFolderHeightReader.cs)                  | FD-05, TR-03 · 배타 잠금을 잡은 트랜잭션, Mount 내부 ID, 폴더 내부 ID, 허용 높이(1 이상)                                 | 폴더 자신을 1로 세어, 가장 깊은 하위 폴더까지의 단계가 허용 높이를 넘으면 `true`다. 휴지통에 있는 하위 폴더는 세고, 파일과 `PURGING`·`PURGED` 폴더는 세지 않으며 그 아래로도 내려가지 않는다. 허용 높이보다 한 단계 아래까지만 내려간다. 폴더가 지정 Mount에 없으면 `false`다.                                                                                                         | 구현  |
| RP-34 | 이름 점유 확인 · [IContentNameConflictReader](../../src/CloudSharp.Core/Abstractions/Persistence/Contents/IContentNameConflictReader.cs)   | FD-04·05, FL-02, TR-03 · Mount 내부 ID, 부모 폴더 내부 ID(`null`은 최상위), 비교 이름, 제외할 항목 ID                  | 같은 위치에서 `ACTIVE`·`TRASHING`·`RESTORING` 파일이나 폴더가 같은 비교 이름을 점유하면 `true`다. 제외할 항목은 변경 중인 항목 자신이다. 사전 확인일 뿐이며, 최종 판정은 `ux_entries_parent_name_live`가 한다.                                                                                                                                   | 구현  |
| RP-35 | 폴더 변경 등록 · [IFolderWriter](../../src/CloudSharp.Core/Abstractions/Persistence/Folders/IFolderWriter.cs)                              | FD-04(`AddAsync`), FD-05·TR-02~04·06·07(`UpdateAsync`) · 새 `Folder`, 또는 변경한 `Folder`와 조회 때 관찰한 버전 | `AddAsync`는 `directory_entries`(`FOLDER`) 행과 `folders` 행을 함께 등록한다. `UpdateAsync`는 `directory_entries`의 변경을 등록하며, 관찰한 버전을 EF 동시성 원본 값으로 둔다. 저장은 UseCase가 Unit of Work에 요청한다.                                                                                                             | 구현  |

## 잠금과 트랜잭션

- **순서.** 폴더 쓰기 UseCase는 트랜잭션 첫 단계에서 RP-29로 Mount 행을 잠근다. 그다음 같은 트랜잭션에서 RP-12로 Space 상태를 다시 읽고, RP-30·31·33·34로 확인한 뒤 RP-35로 등록한다. Space 행은 잠그지 않는다. 실행기의 기본 격리 수준은 READ COMMITTED라서, 잠금을 기다린 뒤에는 최신 커밋 행을 읽는다. 따라서 잠금 뒤의 조회에는 먼저 커밋된 이동, 휴지통 요청, Mount 보관이 반영된다. [Folder 변경 흐름](../use-cases/folder-use-cases.md#변경-흐름과-트랜잭션)
  - [FA-06](file-analysis-repositories.md#계획과-재시도의-트랜잭션)은 보관과 사용자 재시도를 직렬화하려고 같은 공유 잠금을 먼저 얻는다. 실행 조회 뒤 RP-39로 파일 항목과 Space도 잠근다.
- **모드.** 공유 잠금끼리는 충돌하지 않는다. 그래서 같은 Mount에서 생성, 이름 변경, 파일 변경이 동시에 진행된다. 배타 잠금은 공유 잠금과도, 다른 배타 잠금과도 충돌한다. 그래서 부모를 바꾸는 FD-05, 폴더 대상 휴지통 요청(TR-02~04), 보존 기간 만료 처리(TR-07)는 같은 Mount의 다른 쓰기와 차례로 실행된다.
  - Mount 보관과 설정 변경의 `UPDATE`도 두 모드와 충돌한다. 보관이 커밋된 뒤 잠금을 얻은 쓰기는 `ARCHIVED`를 읽고 409로 끝난다.
  - 배타 모드는 `FOR UPDATE`가 아니므로, 다른 테이블에 행을 추가할 때의 FK 확인(`FOR KEY SHARE`)은 막지 않는다.
- **구현.** RP-29는 [RP-19](space-invite-repositories.md)처럼 [DapperDbSession](../../src/CloudSharp.Infrastructure/Persistence/Transactions/DapperDbSession.cs)의 연결로 현재 트랜잭션에서 실행한다. 저장된 Mount 상태를 변환할 수 없으면 `InvalidOperationException`을 던진다. 알려진 가용성 장애는 `DEPENDENCY_UNAVAILABLE`이다.
  - 잠금 포트(RP-29)와 쓰기 포트(RP-35)는 활성 트랜잭션이 없으면 `InvalidOperationException`을 던진다.
  - RP-30~32는 FD-02, CT, SH-09처럼 트랜잭션 밖에서도 호출되므로 트랜잭션을 요구하지 않는다.

## 조회

- **폴더.** RP-30은 공용 `ExecuteReadAsync`와 `AsNoTracking`으로 읽고 [FolderEntity](../../src/CloudSharp.Infrastructure/Persistence/Entities/FolderEntity.cs)의 `ToDomain()`으로 복원한다. 부모 PublicId는 같은 Mount의 부모 항목에서 함께 읽는다.
- **사슬.** RP-31·32는 `parent_folder_id`를 따라 올라가는 재귀 조회 한 번으로 읽는다. 깊이 상한이 100단계이므로 사슬은 100개를 넘지 않는다. RP-32는 Space 범위로 묶으므로, CT-04처럼 여러 Mount의 폴더도 함께 읽을 수 있다.
  - 사슬 하나는 한 SQL 문장 안에서 읽으므로 일관된다. 다만 트랜잭션 없이 읽는 FD-02에서는 RP-30과 RP-31 사이에 다른 요청의 이동이 끼어들 수 있으며, Folder 유즈케이스는 이를 허용한다.
  - 시작 폴더만 `folders`와 조인해 폴더인지 확인한다. 재귀 단계에서는 다시 조인하지 않는다. 부모 FK(`fk_entries_parent_folder`)가 부모는 같은 Mount의 폴더임을 보장하기 때문이다.
  - 재귀 조회는 폴더 자신을 포함해 100개까지만 읽는다. 그 안에서 부모가 없는 최상위 폴더에 닿지 못하면 순환이나 상한 초과 같은 잘못된 저장값이다. 이때는 잘린 사슬을 반환하지 않고 `InvalidOperationException`을 던져, 공통 계약대로 호출자에게 전파한다. 잘린 사슬을 반환하면 UseCase가 이를 정상 위치로 받아들여 `ancestors`가 틀리기 때문이다.
  - RP-33은 허용 높이보다 한 단계 아래에서 멈추므로 같은 처리가 필요 없다.
- **높이.** RP-33은 하위 폴더만 재귀로 내려간다. 자식은 `entry_type = 'FOLDER'` 조건으로, 폴더 행만 담은 부분 인덱스 `idx_entries_child_folders`에서 찾는다. 파일까지 읽으면 비용이 하위 트리의 파일 수에 비례하고, 그만큼 Mount 배타 잠금이 길어지기 때문이다. 배타 잠금 안에서 읽으므로, 같은 Mount의 생성·이동이 그 사이에 끼어들지 않는다.
  - `PURGING`·`PURGED` 폴더에서 멈추고 그 아래로 내려가지 않는다. `PURGING` 조상 아래의 `TRASHED` 항목은 복원 요청이 409 `TRASH_OPERATION_CONFLICT`로 막히고 영구 삭제는 되돌릴 수 없어서, 다시 활성화되지 않기 때문이다. [복원 요청의 조상 확인](../use-cases/trash-use-cases.md#공통-흐름)
- **이름.** RP-34의 조건은 이름 유일성 인덱스와 같다. 같은 Mount와 부모(최상위는 `parent_folder_id IS NULL`), 같은 비교 이름, `ACTIVE`·`TRASHING`·`RESTORING` 상태를 본다. 비교 이름은 Core가 trim과 `ToUpperInvariant`로 정규화해 넘긴다.
  - 업로드 예약 확인은 아직 없다. Upload를 구현할 때 이 포트에 만료 전 `ACTIVE` 예약(`file_reservations`)과의 충돌 확인을 더한다. 만료 판정은 [시간 정책](../../.llm/common/time.md)에 따라 DB 서버 시각이 아니라 `IClock.UtcNow`를 기준으로 한다. [예약 유일성](../../.llm/domains/file-reservation.md#동시성트랜잭션)

## 저장

- **추가.** RP-35의 `AddAsync`는 `FolderEntity.FromDomain`으로 두 행을 만든다. DB가 생성한 공통 ID는 저장할 때 `folders` 행에 전달된다. 입력 `Folder`에는 생성된 ID를 다시 쓰지 않는다. FD-04 응답에는 내부 ID가 필요 없으므로, 저장한 뒤 다시 읽지 않는다.
- **변경.** `UpdateAsync`는 같은 ID의 추적 엔티티가 있으면 재사용하고, 없으면 매핑해 갱신 대상으로 등록한다.
  - `folders` 행에는 바뀌는 열이 없으므로 `directory_entries`만 갱신한다. 도메인에는 Mount를 바꾸는 행위가 없으므로 Mount는 바뀌지 않는다. 다른 Mount의 스냅샷을 넘기는 것은 호출자의 programmer error이며 포트 계약 밖이다.
  - 바뀐 값이 없어도 버전 열을 갱신 대상으로 두어, 저장할 때 버전을 검사한다. User·Mount 저장과 같은 방식이다.
- **저장 오류.** Unit of Work는 `ux_entries_parent_name_live` 위반을 `CONTENT_NAME_CONFLICT`로 바꾼다. 각 UseCase는 이를 자기 오류 코드로 다시 바꾸며, Folder 유즈케이스는 `FOLDER_NAME_CONFLICT`를 쓴다. 버전 충돌은 `PRECONDITION_FAILED`다. 그 밖의 FK·CHECK 위반은 내부 제약 실패로 남는다. [Folder 선행 변경](../use-cases/folder-use-cases.md#선행-변경) · [저장 오류 변환](../../src/CloudSharp.Infrastructure/Persistence/Transactions/README.md#저장-오류-변환)
- **스키마.** `directory_entries`·`folders`의 EF 엔티티와 Configuration, `directory_entry_type_t`·`content_lifecycle_status_t` enum 매핑이 선행 조건이다. `trash_operations`를 가리키는 `fk_entries_trash_operation`은 TrashOperation 엔티티를 만들 때 함께 더한다.
- **등록.** 구현한 포트는 [AddPostgreSqlPersistence](../../src/CloudSharp.Infrastructure/Persistence/DbContext/PersistenceServiceCollectionExtensions.cs)에 scoped로 등록한다. UseCase는 생성자의 포트가 모두 등록되어야 동작하며, 그 전에는 `DEPENDENCY_UNAVAILABLE`을 반환한다. 스켈레톤을 등록하면 이 결과가 예외로 바뀌므로, 구현을 마친 포트만 등록한다. RP-12, RP-29, Unit of Work, 실행기, `IClock`은 이미 등록되어 있다. 유즈케이스별로 더 필요한 포트는 다음과 같다.
  - FD-02: RP-30·31
  - FD-04: RP-30·31·34·35와 Unit of Work의 이름 위반 변환
  - FD-05: FD-04의 포트와 RP-33

## 검증 기준

PostgreSQL 통합 테스트로 다음을 확인한다.

- **잠금.** 트랜잭션 밖에서 호출하면 예외다. 공유 잠금 두 개는 함께 잡힌다. 배타 잠금은 공유·배타 잠금이 풀릴 때까지 기다린다. 기다리는 동안 Mount 보관이 커밋되면, 잠금을 얻은 뒤 `ARCHIVED`를 읽는다. 없는 Mount는 `null`이다.
- **조회.**
  - 다른 Mount의 폴더 PublicId와 파일 PublicId는 `null`이다. `PURGED` 폴더는 그대로 읽는다.
  - 사슬은 자신부터 최상위까지의 순서와 표시 이름을 담는다. 다른 Mount의 폴더 ID로 조회하면 빈 목록이다.
  - 일괄 조회는 조상을 함께 가진 여러 폴더와, 키가 빠지는 다른 Space의 폴더로 확인한다.
  - SQL로 넣은 순환 부모 참조와 101단계 사슬은 두 사슬 조회 모두 `InvalidOperationException`이다.
- **높이.** 높이가 허용 높이와 같으면 `false`, 한 단계 더 깊으면 `true`다. `TRASHED` 하위 폴더는 세고, 파일과 `PURGING`·`PURGED` 폴더는 세지 않는다. `PURGING` 폴더 아래의 `TRASHED` 폴더도 세지 않는다.
- **이름.** 다음을 확인한다.
  - 파일과 폴더의 교차 충돌
  - 최상위와 폴더 하위가 서로 다른 이름 공간인지
  - `TRASHING`·`RESTORING`은 이름을 점유하고 `TRASHED`는 점유하지 않는지
  - 제외할 항목 ID가 충돌에서 빠지는지
- **저장.** 다음을 확인한다.
  - 저장 전에는 DB에 반영되지 않는다.
  - 두 행이 같은 ID를 공유한다.
  - 같은 이름을 동시에 만들면 하나는 `CONTENT_NAME_CONFLICT`다.
  - 오래된 버전과 바뀐 값이 없는 갱신 모두 버전을 검사한다.
  - 같은 트랜잭션에서 저장한 뒤 다시 갱신할 수 있다.
