# File 유즈케이스

CloudSharp Production v1에서 Mount 안의 파일을 조회하고 이름을 바꾸거나 옮기는 유즈케이스를 다룬다. 다운로드·미리보기·공유가 함께 쓰는 파일 접근 판정과 보안 검사 결과 반영도 포함한다. 파일 생성은 Upload finalize가, 휴지통 이동·복원·영구 삭제는 TrashOperation이 맡으며, 이 문서는 그 경계만 정한다. [File 도메인 설계](../../.llm/domains/file.md) · [콘텐츠 API 설계](../../.llm/api/content-transfer.md#4-file) · [콘텐츠 테이블](../../.llm/database/content.md#files) · [File 도메인 코드](../../src/CloudSharp.Core/Domain/Files/File.cs) · [Folder 유즈케이스](folder-use-cases.md)

현재 Core에는 `File` 도메인 모델과 목록용 `FileChildDto`·`FileTagDto`만 있다. 파일 유즈케이스·저장소·endpoint는 아직 없다. Folder 유즈케이스가 구현한 잠금·폴더 조회·조상 확인·이름 충돌 포트를 재사용하고, 아래 계약을 구현 기준으로 삼는다.

## 공통 규칙

- `S`와 `M`은 [Folder 유즈케이스](folder-use-cases.md#공통-규칙)와 같고, `F`는 `M/files/{filePublicId}`다. 행위자는 활성 계정의 Session 사용자다. 설계상 MCP(`files:read`·`files:write`)도 허용 대상이지만 연결은 후속 작업이다.
- **인가.** `MountAuthorizationFilter`가 Mount 유효 권한을 확인하고, 유즈케이스는 `AuthorizedMountContext`를 받는다. 조회에는 `FILES_READ`, 변경에는 `FILES_WRITE`가 필요하다. 권한 부족은 미존재와 같은 404로 마스킹한다(`maskPermissionDenied: true`). 조회는 Space와 Mount가 `ACTIVE`·`ARCHIVED`일 때, 변경은 둘 다 `ACTIVE`일 때 허용한다. 파일별 ACL은 없다. [콘텐츠 권한 계약](../../contracts/permissions/README.md#콘텐츠전송-endpoint)
- **소속.** 파일 PublicId는 경로의 Mount 안에서만 해석한다. 다른 Mount·Space의 파일, 파일 자리에 넣은 폴더 PublicId, `parentFolderPublicId`에 넣은 파일 PublicId는 모두 미존재와 같은 404다.
- **이름.** 이름 규칙과 비교 이름은 Folder와 같으며, 파일과 폴더가 한 이름 공간을 공유한다. 확장자는 이름의 일부다. 확장자를 바꿔도 서버가 판별한 `mimeType`은 바뀌지 않는다.
- **물리 객체.** 이름 변경·이동·휴지통 처리는 `storage_object_key`를 바꾸지 않고 저장소 객체도 옮기지 않는다. 저장소 객체는 영구 삭제(PURGE)에서만 지운다. storage provider·key와 저장 경로는 응답·로그·오류에 노출하지 않는다.
- **수명 주기와 접근 상태.** 파일 상태에 따라 아래 표처럼 처리한다. 검사 상태 `PENDING`·`PASSED`·`FAILED`는 접근을 막지 않는다(도메인 기본값). 접근은 `MALICIOUS` 판정으로 `QUARANTINED`가 된 경우에만 막힌다.

| 파일 상태 | 상세(FL-01) | 부모 위치의 목록 | 변경(FL-02) | 접근 판정(FL-03) |
|---|---|---|---|---|
| `ACTIVE`·`AVAILABLE` | 200 | 표시 | 조상이 모두 `ACTIVE`이면 허용 | 조상이 모두 `ACTIVE`이면 허용 |
| `ACTIVE`·`QUARANTINED` | 200 | 표시 | 조상이 모두 `ACTIVE`이면 허용 | 409 `FILE_QUARANTINED` |
| `TRASHING` | 200 | `lifecycleStatus`와 함께 표시 | 409 | 409 |
| `TRASHED` | 200 | 표시하지 않음(휴지통 목록에서 조회) | 409 | 409 |
| `PURGING`·`PURGED` | 404 | 표시하지 않음 | 404 | 404 |

별도 표기가 없는 409는 `FILE_INVALID_STATUS`다. 파일이 `ACTIVE`여도 조상 폴더 중 하나가 `ACTIVE`가 아니면 변경과 접근 판정은 같은 409를 반환한다. 상세와 목록은 파일 자신의 상태만 보여 준다.

## 유즈케이스 목록

| ID | 유즈케이스 | API | 행위자·조건 | 성공 결과 |
|---|---|---|---|---|
| FL-01 | 파일 상세 조회 | `GET F` | `FILES_READ` | 200, 파일 상세와 ETag |
| FL-02 | 파일 이름 변경·이동 | `PATCH F` | `FILES_WRITE`, 활성 Space·Mount, 파일 `If-Match` | 200, 변경된 상세와 ETag |
| FL-03 | 파일 접근 판정 (내부) | 없음. 다운로드·미리보기·썸네일·공유가 호출 | 호출자가 인가를 마친 요청 또는 유효한 grant | 원문 접근에 필요한 파일 정보 |
| FL-04 | 보안 검사 결과 반영 (내부) | 없음. `MALWARE_SCAN` 분석을 완료하는 Worker | 시스템 | 검사·접근 상태 갱신과 Outbox 기록 |

파일 생성·삭제 endpoint는 두지 않는다. 파일은 Upload finalize로만 생기고, 휴지통 이동·복원·영구 삭제는 `S/trash-operations`로만 한다. 파일 복사와 버전 관리는 Production v1 범위 밖이다. 구현은 기획서 로드맵에 맞춘다. FL-01·FL-02는 Folder·File metadata(P2-02), FL-03은 다운로드(P2-06), FL-04는 파일 검사·격리(P3-04)와 함께 진행한다.

## 조회

- **FL-01 상세.** `filePublicId`, `spacePublicId`, `mountPublicId`, `parentFolderPublicId`(최상위는 null), `name`, `sizeBytes`, `mimeType`, `checksum`, `lifecycleStatus`, `scan`(`status`, `updatedAt`), `accessStatus`, `preview`, `aiMetadata`, `tags`, `createdAt`, `updatedAt`을 반환한다. Core는 SHA-256을 소문자 hex로 넘기고, API가 `{"algorithm": "SHA256", "value": base64url}`로 바꾼다. 서버가 checksum을 확정하지 않은 파일은 `checksum: null`이다. 내부 ID, 생성자, storage 정보는 반환하지 않는다. FL-02 응답도 같은 형식이다.
- **ETag.** 함께 읽은 파일 버전으로 ETag를 만든다. 버전은 이름·위치·수명 주기·검사 결과가 바뀔 때만 오른다. 미리보기·AI 요약·태그는 다른 Aggregate의 값이라 버전에 반영되지 않는다. 따라서 이 ETag는 `If-Match`에만 쓰고 `If-None-Match` 조건부 조회에는 쓰지 않는다.
- **표시 범위.** `PURGING`·`PURGED` 파일은 404다. `TRASHED` 파일은 휴지통 화면에서 상세를 보여 주도록 200으로 반환한다. 조상 폴더의 상태는 반영하지 않으므로 휴지통 처리 중인 폴더 아래의 파일도 자신의 상태로 보인다. 그런 파일의 원문 접근은 FL-03이 막는다.
- 조회에는 트랜잭션과 잠금을 쓰지 않는다. 파일 snapshot과 분석·태그 정보는 따로 읽으므로 그 사이의 변경이 섞일 수 있다. 응답의 버전과 파일 필드는 항상 같은 snapshot에서 나온다.

### 목록 항목

FD-01·FD-03의 파일 항목과 검색 결과 항목은 FL-01과 같은 규칙으로 `previewStatus`와 `tags`를 계산한다. [Folder 목록](folder-use-cases.md#조회) · [항목 DTO](../../src/CloudSharp.Core/UseCases/Folders/Dtos/ContentChildDto.cs)

- **파일 항목.** `entryType: FILE`, `publicId`, `parentFolderPublicId`, `name`, `sizeBytes`, `mimeType`, `lifecycleStatus`, `scanStatus`, `accessStatus`, `previewStatus`, `tags`, `updatedAt`을 담는다. 파일의 `updatedAt`은 이름·위치·수명 주기·검사 결과가 바뀐 시각이다. 그래서 검사가 끝나면 `UPDATED_AT` 정렬에서 위치가 바뀐다. `SIZE` 정렬은 `sizeBytes`를 쓴다.
- **미리보기 상태.** `FilePreviewPolicy` 하나가 상세의 `preview`와 항목의 `previewStatus`를 계산한다. 표의 위에서부터 처음 맞는 조건을 쓴다. "반영된 결과"는 `files.latest_*_analysis_id`가 가리키는 마지막 완료 결과다. 재분석 중에는 반영된 결과를 유지한다.

| 조건 | `status` | `kind` |
|---|---|---|
| 도메인 `CanPreview` 실패(`ACTIVE`가 아니거나 `QUARANTINED`) | `BLOCKED` | null |
| 반영된 `METADATA` 결과가 없고, 분석이 없거나 대기·진행 중 | `PENDING` | null |
| 반영된 `METADATA` 결과가 없고, 마지막 분석이 실패 | `FAILED` | null |
| 반영된 결과에 미리보기 종류가 없음 | `UNSUPPORTED` | null |
| 그 외 | `AVAILABLE` | 결과의 미리보기 종류 |

`thumbnailAvailable`은 `BLOCKED`가 아니고 반영된 `THUMBNAIL` 결과가 있을 때만 true다. 미리보기 종류는 `METADATA` 결과에 담는다. 종류 목록(`TEXT`·`IMAGE`·`PDF`·`AUDIO`·`VIDEO` 후보)과 HTML·SVG 같은 active content의 처리는 미리보기 설계에서 확정하며, active content는 기획서 보안 기준대로 inline으로 열지 않는다. FileAnalysis를 구현하기 전에는 반영된 결과가 없으므로, 접근 가능한 파일은 모두 `PENDING`이고 `thumbnailAvailable`은 false다.

- **AI 요약.** `aiMetadata`는 최신 `AI_METADATA` 분석의 `status`와 `schemaVersion`, 그리고 반영된 결과의 `summary`만 담는다. 분석 계획이 없거나 파일이 `QUARANTINED`이면 null이다. provider, model, prompt, 실행 이력, 내부 오류는 반환하지 않는다. 목록 항목에는 넣지 않는다.
- **태그.** 삭제되지 않은 FileTag 중 `ACTIVE` Tag에 연결된 것만 담는다. 같은 Tag가 MANUAL과 AUTO로 함께 연결되면 MANUAL 하나로 표시한다. 같은 Tag의 AUTO 연결이 여럿이면 가장 높은 `confidence` 하나로 표시한다. MANUAL, AUTO 순서로 놓고, 각 그룹은 Tag 비교 이름과 PublicId로 정렬한다. 항목 필드는 `tagPublicId`, `name`, `color`, `source`, `confidence`(MANUAL은 null)다.
- 한 페이지의 분석 정보와 태그는 파일 ID 집합으로 한 번에 읽는다(`IFileAnnotationReader`).

## 변경 흐름과 트랜잭션

FL-02는 [FD-05](folder-use-cases.md#변경-흐름과-트랜잭션)와 같은 순서로 처리하되, 파일에 맞게 다음 규칙을 적용한다.

1. **잠금.** 이름만 바꾸든 부모까지 바꾸든 Mount 행을 공유 잠금(`FOR SHARE`)으로 잠근다. 파일에는 하위 항목이 없어 순환이 생기지 않는다. 목적지 폴더의 이동과 휴지통 요청은 배타 잠금을 쓰므로 이 공유 잠금과 직렬화된다. 잠근 행으로 Mount의 Space 소속과 `ACTIVE` 상태를 다시 확인하고, 같은 트랜잭션에서 Space 상태도 다시 읽는다. 둘 중 하나가 보관 상태이면 409 `MOUNT_ARCHIVED` 또는 `SPACE_ARCHIVED`다.
2. **본문.** `name`, `parentFolderPublicId` 중 하나 이상이 필요하며 `name: null`은 400이다. `parentFolderPublicId`를 생략하면 현재 위치를 유지하고, null이면 Mount 최상위로, PublicId면 같은 Mount의 해당 폴더로 옮긴다. API는 생략과 null을 구분해 바인딩한다. 이름 형식은 트랜잭션 전에 검사한다.
3. **처리 순서.** 대상 파일 조회(404) → `If-Match` 대조(412) → 대상 파일과 현재 조상의 `ACTIVE` 확인(409 `FILE_INVALID_STATUS`) → 부모를 보냈으면 목적지 폴더 조회(404)와 목적지·조상의 `ACTIVE` 확인(409 `FOLDER_INVALID_STATUS`) → 변경 여부 판단 → 이름 충돌 확인 → 도메인 행위 → 저장 순서로 처리한다.
   - 상태 오류 코드는 문제가 된 리소스를 가리킨다. 대상 파일 쪽이면 `FILE_INVALID_STATUS`, 목적지 폴더 쪽이면 `FOLDER_INVALID_STATUS`다. 파일 이동에는 순환 검사가 없다.
   - 격리 여부는 변경을 막지 않는다. 격리된 파일도 이름을 바꾸거나 옮길 수 있으며, 접근 차단은 그대로 유지된다.
4. **이름 충돌.** 목적지 위치에 비교 이름이 같은 (a) `ACTIVE`·`TRASHING` 파일·폴더나 (b) 만료 전 `ACTIVE` 업로드 예약이 있으면 409 `FILE_NAME_CONFLICT`다. 자기 자신은 제외하므로 대소문자만 바꾸는 변경은 성공한다. 저장 시 `ux_entries_parent_name_live` 위반(`CONTENT_NAME_CONFLICT`)도 같은 오류로 바꾼다. (b) 확인은 Upload 구현과 함께 연결한다.
5. **저장과 응답.** `File.UpdateNameAndParent`가 이름과 부모를 함께 검증하고, 실제로 바뀐 경우에만 버전과 `updatedAt`을 한 번 올린다. 조회 때 관찰한 버전을 낙관적 동시성 원본 값으로 저장한다. 이름과 위치가 그대로인 요청은 저장하지 않고 현재 ETag와 함께 200을 반환한다. 응답은 FL-01 형식이며, 미리보기·AI 요약·태그는 같은 트랜잭션에서 읽는다. 도메인의 `FileRenamed`·`FileMoved` 이벤트는 Outbox를 구현한 뒤 바뀐 항목마다 같은 트랜잭션에 기록한다.
6. **확장자 정책.** 업로드에서 차단하는 확장자로 이름을 바꾸면 그 정책을 우회할 수 있다. 그래서 FL-02도 업로드 생성과 같은 파일명 안전 정책(`Policies/FileSafety`)을 최종 이름에 적용한다. 차단 목록과 오류 코드는 Upload 유즈케이스에서 정한다. 그 전까지 FL-02는 공통 이름 규칙만 적용한다.

## 접근 판정 (FL-03)

FL-03은 원문 바이트나 내용에서 파생한 결과를 내보내기 전에 거치는 단일 판정이다. 다운로드 grant 발급과 스트림, 미리보기, 썸네일, 공유 링크 생성과 공개 접근이 이 판정을 호출한다. 도메인의 `CanDownload`·`CanPreview`·`CanShare`는 파일 자신의 상태만 보므로, FL-03이 범위와 조상 확인을 더한다.

1. **진입.** 인가된 요청은 `AuthorizedMountContext`와 파일 PublicId로 파일을 읽는다. grant 스트림은 grant에 저장된 파일 내부 ID로 읽고, 읽은 파일의 PublicId가 grant의 `FilePublicId`와 같은지 확인한다. 요청 주체의 권한은 호출자가 확인한다. 사용자 grant는 발급 시점의 권한을 기준으로 한다.
2. **범위.** 다음 경우는 `RESOURCE_NOT_FOUND`다: 파일이 없을 때, 다른 Mount·Space 소속일 때, 파일이 `PURGING`·`PURGED`일 때, Mount가 없을 때, Space가 `ACTIVE`·`ARCHIVED`가 아닐 때. 보관된 Space·Mount의 파일도 내려받을 수 있다.
3. **파일 상태.** 용도(`DOWNLOAD`·`PREVIEW`·`THUMBNAIL`·`SHARE`)에 맞는 도메인 판정을 호출한다. 파일이 `ACTIVE`가 아니면 `FILE_INVALID_STATUS`, `QUARANTINED`면 `FILE_QUARANTINED`다. 현재는 세 판정의 규칙이 같다.
4. **조상.** 부모부터 최상위까지 모든 폴더가 `ACTIVE`여야 하며, 아니면 `FILE_INVALID_STATUS`다. 폴더 휴지통 요청은 루트만 즉시 `TRASHING`으로 바꾸고 하위 파일은 Worker가 나중에 처리한다. 이 확인이 없으면 요청 직후에도 하위 파일을 내려받을 수 있다.
5. **결과.** 파일 내부 ID·PublicId, Space·Mount 내부 ID, 이름, 크기, MIME, SHA-256, storage provider·key, 버전, 조상 폴더 ID 목록을 반환한다. storage 정보는 Core와 Infrastructure 안에서만 쓴다. 조상 목록은 폴더 대상 공유 링크가 파일이 공유 root 아래에 있는지 확인할 때 쓴다.

- 저장소 객체의 존재 확인과 열기는 호출자가 storage port로 처리한다. FL-03은 DB에 기록된 상태만 판정한다.
- 판정에는 트랜잭션과 잠금을 쓰지 않는다. 판정 직후 커밋된 휴지통 요청이나 격리가 이미 시작된 응답을 끊지는 않는다. 다만 스트림은 Range 요청마다 FL-03을 다시 거치므로 다음 요청부터 거부된다.
- 파일, 조상 사슬, Mount·Space 상태는 `IFileAccessReader`가 한 번의 조회로 읽는다. 스트림의 Range 요청마다 호출되기 때문이다.
- HTTP 변환은 호출자가 한다. 인가된 사용자 경로는 409를 그대로 반환한다. 이 사용자는 FL-01로 이미 같은 상태를 볼 수 있으므로 숨길 정보가 없다. grant와 공개 공유 경로는 각 계약에 따라 404로 마스킹한다.

## 보안 검사 결과 반영 (FL-04)

`MALWARE_SCAN` 분석을 완료하는 Worker 유즈케이스가 같은 트랜잭션에서 검사 결과를 파일에 반영한다. 분석 완료, File 갱신, Outbox 기록은 함께 커밋되거나 함께 취소된다. [FileAnalysis 도메인](../../.llm/domains/file-analysis.md)

- **판정 매핑.** 정상이면 `MarkScanPassed`, 재시도를 모두 소진한 기술적 실패이면 `MarkScanFailed`, 악성이면 `Quarantine`을 호출한다. `Quarantine`은 `scanStatus=MALICIOUS`와 `accessStatus=QUARANTINED`를 함께 설정하며, DB CHECK도 이 조합을 보장한다. 격리를 해제하는 행위는 v1에 없다.
- **대상 상태.** 검사는 `PENDING` 상태에서만 끝낼 수 있다. 파일이 `TRASHING`·`TRASHED`·`PURGING`이어도 결과를 반영하므로, 휴지통에서 복원한 파일도 격리 상태를 유지한다. 파일이 `PURGED`이거나 이미 삭제됐으면 파일은 바꾸지 않고 분석만 종료한다. 사용자 쓰기가 아니므로 Space·Mount가 보관 상태여도 반영한다.
- **잠금과 동시성.** 트리 구조가 바뀌지 않으므로 Mount 잠금은 쓰지 않는다. 내부 ID로 파일을 읽고 관찰한 버전으로 저장한다. 사용자 변경이나 휴지통 batch와 버전이 충돌하면 롤백하고, Worker가 같은 job을 다시 처리한다. 재전달된 job은 분석이 이미 완료된 것을 확인하고 아무것도 바꾸지 않는다.
- **버전.** 검사 결과를 반영해도 파일 버전과 `updatedAt`이 오른다(현재 도메인 동작). 상세의 `scan`·`accessStatus`가 바뀌기 때문이다. 그래서 업로드 직후 받은 ETag로 변경을 보내면 412가 될 수 있다. 이때 클라이언트는 FL-01로 ETag를 다시 받는다.
- **후속 처리.** `FileScanPassed`·`FileScanFailed`·`FileQuarantined` 이벤트를 Outbox에 기록한다. 격리는 감사 이벤트와 알림의 대상이다. 기존 grant와 공유 링크는 지우지 않아도 FL-03에서 거부된다. 썸네일과 AI 요약은 projection에서 숨겨진다.

## 오류 계약

| 상황 | API 결과 |
|---|---|
| 잘못된 UUID·필드, 빈 PATCH, `name: null`, 이름 규칙 위반, 잘못된 `If-Match` 형식 | 400 `REQUEST_VALIDATION_FAILED`(이름 오류는 `name`/`CONTENT_NAME_INVALID`) |
| Session 인증 실패 | 401 공통 인증 오류 |
| Space·Mount·파일 미존재, 다른 Mount·Space의 파일, 파일 자리의 폴더 PublicId, 부모 자리의 파일 PublicId, `MOUNT_VIEW`·`FILES_READ`·`FILES_WRITE` 부족, `PURGING`·`PURGED`인 파일이나 목적지 폴더 | 404 `RESOURCE_NOT_FOUND` |
| 대상 파일이나 그 조상이 `ACTIVE`가 아님 | 409 `FILE_INVALID_STATUS` |
| 목적지 폴더나 그 조상이 `ACTIVE`가 아님 | 409 `FOLDER_INVALID_STATUS` |
| 목적지에 비교 이름이 같은 파일·폴더·업로드 예약이 있음 | 409 `FILE_NAME_CONFLICT` |
| 보관된 Space·Mount에 쓰기 | 409 `SPACE_ARCHIVED`·`MOUNT_ARCHIVED` |
| 파일 ETag 불일치 또는 저장 시 버전 충돌 | 412 `PRECONDITION_FAILED` |
| FL-02의 `If-Match` 누락 | 428 `PRECONDITION_REQUIRED` |
| PostgreSQL 가용성 장애 | 503 `DEPENDENCY_UNAVAILABLE` |

필터의 확인 순서와 도메인 불변 조건 위반(`CONTENT_INVALID_STATE`)의 409 `REQUEST_CONFLICT` 변환은 Folder와 같다. FL-03을 쓰는 인가된 사용자 경로는 위 표에 더해 격리 파일에 409 `FILE_QUARANTINED`를 반환한다. [Folder 오류 계약](folder-use-cases.md#오류-계약)

## 생성·휴지통·전송과의 경계

- **생성(Upload finalize).** finalize는 공유 잠금 안에서 대상 폴더와 조상이 `ACTIVE`인지, 이름이 충돌하지 않는지 확인한다. 그다음 `File.Create`에 Space·Mount·대상 폴더의 내부 ID, 업로드 요청자, 예약 이름, storage provider와 최종 key, 실제 크기, 서버가 판별한 MIME, 서버가 확인한 SHA-256(없으면 null), `IClock.UtcNow`를 넘긴다. 파일은 `ACTIVE`·`PENDING`·`AVAILABLE` 상태, 버전 1로 생긴다. 같은 트랜잭션에서 예약 소비, Space 예약량의 사용량 전환, Upload 완료, `FileCreated` Outbox를 기록한다. 이 이벤트가 `MALWARE_SCAN`·`METADATA`·`THUMBNAIL`·`AI_METADATA` 분석 계획을 만든다. [업로드 파이프라인](../../.llm/pipeline/upload.md)
- **휴지통.** 단일 파일도 비동기 TrashOperation으로 처리한다.
  - TRASH 요청은 대상과 조상이 `ACTIVE`인지 확인하고 `BeginTrash`로 즉시 `TRASHING`을 만든다. 이후 Worker가 `MarkTrashed`를 호출한다.
  - RESTORE는 목적지를 생략하면 원래 부모로, null이면 Mount 최상위로 `Restore`하며 FL-02의 위치 확인과 이름 충돌 규칙을 그대로 쓴다. 원래 부모가 휴지통에 있으면 작업이 실패한다. 이름이 충돌해도 자동으로 바꾸지 않는다.
  - 파일에는 하위 항목이 없으므로 파일 대상 요청은 공유 잠금으로 충분하다. Folder 문서의 배타 잠금은 폴더 대상에만 필요하다. 최종 잠금 방식은 Trash 유즈케이스에서 확정한다. [TrashOperation 도메인](../../.llm/domains/trash-operation.md)
- **영구 삭제.** PURGE 요청은 `BeginPurge`로 `PURGING`을 만든다. Worker는 저장소 객체와 썸네일 같은 파생 자산을 먼저 지우고(이미 없으면 성공으로 본다), 그다음 트랜잭션에서 `MarkPurged`와 Space 사용량 차감을 함께 기록한다. 삭제에 실패하면 파일은 `PURGING`에 남고, 작업은 `TRASH_STORAGE_DELETE_FAILED`로 실패해 재시도 대상이 된다. Mount·Space 사용량은 `PURGED`가 될 때까지 휴지통 파일의 크기를 포함한다. 대상 공유 링크는 폐기하고, 메타데이터 행은 `purged_at`에서 30일 뒤 정리한다.
- **다운로드.** Download 유즈케이스가 맡으며 FL-03을 다음과 같이 사용한다. [다운로드 파이프라인](../../.llm/pipeline/download.md) · [DownloadGrant 도메인](../../.llm/domains/download-grant.md)
  - 발급(`POST F/download-grants`, `FILES_DOWNLOAD`)은 FL-03, 저장소 객체 존재 확인, Redis grant 저장 순서로 처리한다. 객체가 없으면 경고 로그와 지표를 남기고 409 `DOWNLOAD_FILE_UNAVAILABLE`(내부 `FILE_STORAGE_MISSING`)을 반환하도록 제안한다. 요청자는 FL-01로 파일을 볼 수 있으므로 404로 숨길 이유가 없다.
  - 스트림(`GET /public/v2/downloads/{downloadToken}`)은 Range 요청마다 FL-03을 다시 거치고, 판정 실패는 404로 숨긴다. `Content-Disposition`에는 요청 시점의 이름을, `Content-Type`에는 저장된 MIME(없으면 `application/octet-stream`)을 쓴다.
  - 스트림의 `ETag`·`If-Range` 검증값은 파일 버전이 아니라 바이트에 묶인 값(SHA-256, 없으면 파일 PublicId와 크기)으로 만든다. 파일 버전은 이름 변경으로도 바뀌므로, 버전을 쓰면 이어받기 중 이름이 바뀔 때 206 대신 전체 200을 다시 보내게 된다.
  - grant 응답은 재생할 수 없는 secret이다. 그래서 같은 `Idempotency-Key`로 재시도하면 항상 409 `SECRET_RESPONSE_NOT_REPLAYABLE`이 되고 새 키가 필요하다. 발급에는 부수 효과가 없으므로 이 endpoint에 멱등 키를 요구할지 Download 설계에서 다시 검토한다.
- **미리보기·썸네일.** `GET F/preview`는 FL-03과 미리보기 상태를 함께 쓴다. `AVAILABLE`이면 200과 미리보기용 grant, `PENDING`이면 202, `UNSUPPORTED`·`FAILED`이면 409 `PREVIEW_UNSUPPORTED`를 반환하고, `BLOCKED`이면 FL-03의 오류를 반환한다. `GET F/thumbnail`은 FL-03 통과와 `thumbnailAvailable`을 확인하며, 썸네일이 없으면 404 `THUMBNAIL_NOT_AVAILABLE`이다. 두 endpoint 모두 storage key를 노출하지 않는다.
- **공유.** 파일 대상 공유 링크의 생성과 공개 접근은 FL-03(`SHARE`)을 쓴다. 폴더 대상 링크로 파일을 내려받을 때는 FL-03이 반환한 조상 목록에 공유 root가 있는지 확인한다. 공개 경로의 실패는 404 `SHARE_NOT_FOUND`로 숨긴다. [공개 공유 API](../../.llm/api/sharing-public.md)
- **태그.** MANUAL 태그 교체(`PUT S/files/{filePublicId}/tags`, `TAGS_MANAGE`)는 Tag 유즈케이스가 맡고, AUTO 태그는 `AI_METADATA` 분석 완료 트랜잭션이 교체한다. 이 문서는 태그를 읽어 표시만 한다. [Tag 도메인](../../.llm/domains/tag.md)

## Core 구현 계약

| 구성 요소                       | 입력                                                                                            | 결과                                                 |
| --------------------------- | --------------------------------------------------------------------------------------------- | -------------------------------------------------- |
| `GetFileUseCase` (FL-01)    | `GetFileQuery(Mount, FilePublicId)`                                                           | `FileResultDto(File, Version)`                     |
| `UpdateFileUseCase` (FL-02) | `UpdateFileCommand(Mount, FilePublicId, ExpectedVersion, FileNameChange?, FileParentChange?)` | `FileResultDto`                                    |
| `FileAccessPolicy` (FL-03)  | `FileAccessSnapshot`, `FileAccessPurpose`                                                     | `FileAccessTarget`                                 |
| `FilePreviewPolicy`         | 파일 상태, 반영된 `METADATA`·`THUMBNAIL` 결과와 최신 분석 상태                                                | `FilePreviewDto(Status, Kind, ThumbnailAvailable)` |

- `Mount`는 `AuthorizedMountContext`다. `FileDto`는 FL-01의 필드를 담는다. `preview`는 `FilePreviewDto`, `aiMetadata`는 `FileAiMetadataDto(Status, SchemaVersion, Summary)?`, `tags`는 기존 `FileTagDto` 목록이다. `FilePreviewStatus`는 `PENDING`·`AVAILABLE`·`UNSUPPORTED`·`FAILED`·`BLOCKED`다.
- 변경 값 객체는 Folder와 의미가 같다. 생략한 값은 유지하고, `FileParentChange.Value`가 null이면 최상위로 옮긴다.
- FL-04는 FileAnalysis 완료 유즈케이스 안의 한 단계로 구현하며 별도 유즈케이스로 등록하지 않는다. FL-03도 HTTP에 직접 연결하지 않는다. API DI에는 FL-01·FL-02만 `AddLoggedUseCase`로 등록한다.

포트 이름은 구현할 때 조정할 수 있지만 책임은 다음과 같이 나눈다.

| 포트 | 책임 |
|---|---|
| `IFileReader` | Mount 내부 ID와 파일 PublicId로 `File`과 부모 PublicId를 담은 독립 snapshot을 반환한다. 범위 밖이거나 폴더이면 null이다. FL-04를 위해 내부 ID 조회도 제공한다. |
| `IFileWriter` | 관찰한 버전을 원본 값으로 `directory_entries`·`files`의 변경을 등록한다. 새 파일 등록은 Upload finalize가 쓴다. 저장과 커밋은 호출자가 맡는다. |
| `IFileAnnotationReader` | 파일 ID 집합에 대해 반영된 `METADATA`·`THUMBNAIL`·`AI_METADATA` 결과, 최신 분석 상태, 활성 태그를 반환한다. FL-01·FL-02와 목록·검색이 함께 쓴다. FileAnalysis와 Tag를 구현하기 전에는 빈 값을 반환한다. |
| `IFileAccessReader` | 파일 PublicId(Mount 범위)나 내부 ID로 파일, 조상 사슬의 상태, Mount·Space 상태를 한 번의 조회로 읽는다. |

Folder의 `IContentTreeLock`, `ISpaceAuthorizationReader`, `IFolderReader`, `IFolderAncestryReader`, `IContentNameConflictReader`와 공통 `IUnitOfWork`, `ITransactionExecutor`, `IClock`을 재사용한다. [Folder 변경 구현](../../src/CloudSharp.Core/UseCases/Folders/MetadataUpdates/UpdateFolderUseCase.cs) · [Repository 공통 계약](../repositories/persistence-repositories.md)

## 선행 변경

- **도메인.** `File`에 `UpdateNameAndParent`를 추가한다. `Folder`처럼 이름과 부모를 함께 검증하고 버전을 한 번만 올린다. 또 `scan.updatedAt`의 원천이 없으므로 `ScanUpdatedAt`을 추가한다. 이 값은 생성 시각과 검사 완료 시각을 담고 `files.scan_updated_at`(NOT NULL)에 저장한다. 복원할 때는 `CreatedAt ≤ ScanUpdatedAt ≤ UpdatedAt`을 확인한다.
- **오류 코드.** `FILE_NAME_CONFLICT`, 입력 검증용 `FILE_CHANGES_REQUIRED`·`FILE_EXPECTED_VERSION_INVALID`, 다운로드용 내부 코드 `FILE_STORAGE_MISSING`을 추가한다. File 유즈케이스는 `CONTENT_NAME_CONFLICT`를 `FILE_NAME_CONFLICT`로 바꾼다. HTTP 카탈로그에는 `FILE_NAME_CONFLICT`·`FILE_INVALID_STATUS`·`FILE_QUARANTINED`를 409로 등록하고, 아직 없는 Folder 오류 코드와 `MOUNT_ARCHIVED`도 함께 등록한다. [오류 카탈로그](../../src/CloudSharp.Api/Contracts/Mapping/ErrorHttpStatusCodeCatalog.cs)
- **공용 지원.** `FolderUseCaseSupport`의 범위 재확인과 조상 확인을 Files와 함께 쓰도록 콘텐츠 공용 지원으로 옮긴다. 조상 확인은 오류 코드를 직접 고르지 않고 결과만 반환한다. 그래야 대상 쪽은 `FILE_INVALID_STATUS`, 목적지 쪽은 `FOLDER_INVALID_STATUS`를 쓸 수 있다.
- **목록 계약.** `FileChildDto.PreviewStatus`를 문자열에서 `FilePreviewStatus` enum으로 바꾼다. `IContentChildrenReader`는 미리보기와 태그를 계산하지 않고 파일 항목의 기본 필드와 내부 ID만 반환한다. 목록 유즈케이스가 `IFileAnnotationReader`와 `FilePreviewPolicy`로 `previewStatus`·`tags`를 채운다. 미리보기 규칙을 Infrastructure 쿼리에 두지 않기 위해서다.
- **스키마.** `files`의 EF 엔티티와 migration을 `directory_entries`·`folders`와 함께 만들고 `scan_updated_at`을 추가한다. `latest_*_analysis_id` 외래 키는 `file_analyses`를 만들 때 연결한다.

## 추가로 정할 항목

- **재검사.** 도메인은 `PENDING`에서만 검사를 끝낼 수 있다. 그래서 기술적 실패(`FAILED`) 뒤 새 분석으로 다시 검사해도 결과를 반영할 전이가 없다. `FAILED`에서 `PASSED`·`MALICIOUS`로 바로 전이할지, 재검사를 시작할 때 `PENDING`으로 되돌릴지 정한다.
- **격리 해제.** 기획서는 격리 파일을 "관리자 명시적 해제 전"까지 다운로드·공유할 수 없다고 쓴다. 반면 File·AuditEvent 설계는 v1에 해제 행위와 기록 타입을 두지 않는다. 오탐 파일을 휴지통·영구 삭제로만 처리할지, 관리자 해제를 추가할지 정한다.
- **미리보기와 다운로드 권한.** 미리보기는 `FILES_READ`만 요구하지만, PDF·이미지·텍스트·미디어의 inline URL은 원문 바이트를 그대로 보낸다. 따라서 `FILES_DOWNLOAD`를 거부한 Mount에서도 사실상 원문을 받을 수 있다. 원문 inline 미리보기에 `FILES_DOWNLOAD`를 함께 요구할지, `FILES_READ`만 있으면 파생 자산만 제공할지 정한다.
- **Space 경로의 태그·공유.** `PUT S/files/{filePublicId}/tags`와 `S/share-links`는 Mount 도입 전에 만든 경로라 Space 권한만 확인한다. 그래서 `PRIVATE` Mount를 볼 수 없는 사용자도 PublicId만 알면 그 Mount의 파일에 태그를 달거나 공유 링크를 만들 수 있다. 대상 파일이 속한 Mount의 유효 권한을 함께 요구하거나 경로를 `M` 아래로 옮긴다. Folder 문서가 지적한 휴지통 API 문제와 같은 성격이다.
- **태그 교체의 `If-Match`.** 태그 교체 PUT은 `If-Match`를 요구하지만 어느 버전과 대조할지 정해지지 않았다. File 버전을 쓰면 태그 교체도 File 버전을 올려야 하고, 이름 변경과 412로 경합한다. 태그 집합 전용 버전을 둘지 Tag 유즈케이스에서 함께 정한다.

## 검증 기준

- **상세.** `PURGING`·`PURGED` 파일의 404와 `TRASHED` 파일의 200을 확인한다. 다른 Mount의 파일과 파일 자리에 넣은 폴더 PublicId는 404다. checksum의 hex→base64url 변환과 null 처리, 버전으로 만든 ETag도 확인한다.
- **projection.** 격리·휴지통 파일은 `BLOCKED`이고 `thumbnailAvailable`이 false다. 격리 파일의 `aiMetadata`는 null이다. 분석 전 파일의 `PENDING`, 같은 Tag의 MANUAL 우선 표시와 정렬, 상세와 목록의 미리보기 상태 일치를 확인한다.
- **변경.** 이름과 부모를 함께 바꿔도 버전은 1만 오른다. 대소문자만 바꾸는 이름 변경은 성공한다. 파일·폴더 교차 이름 충돌, `TRASHING` 항목의 이름 점유와 `TRASHED` 항목의 이름 해제, 만료 전 예약과의 충돌을 검증한다.
  - 다른 Mount의 폴더나 파일 PublicId를 부모로 지정하면 404다. `TRASHING` 조상 아래의 대상 파일은 `FILE_INVALID_STATUS`, `TRASHING` 목적지는 `FOLDER_INVALID_STATUS`다.
  - 격리 파일의 변경 성공, storage key와 `mimeType` 불변, 변경 없는 요청의 저장 생략과 같은 ETag 반환도 확인한다.
- **동시성.** 오래된 `If-Match`와 검사 결과 반영 이전의 ETag는 412다. 서로 다른 파일을 같은 위치에 같은 이름으로 동시에 옮기면 하나만 성공한다. 목적지 폴더의 휴지통 요청이나 Mount 보관과 경합한 이동은 한쪽으로 직렬화되며, 휴지통 트리 아래에 `ACTIVE` 파일이 남지 않는다.
- **접근 판정.** `PENDING`·`PASSED`·`FAILED`는 허용하고 `QUARANTINED`는 `FILE_QUARANTINED`로 거부한다. `TRASHING`·`TRASHED` 파일과 `TRASHING` 조상 아래 파일은 `FILE_INVALID_STATUS`, `PURGING`·`PURGED`는 404다. 보관된 Space·Mount에서는 허용한다. grant를 발급한 뒤 격리되거나 휴지통 요청이 들어오면 다음 Range 요청부터 거부하는지 확인한다.
- **검사 반영.** 검사가 `PENDING`에서만 완료되는지, 악성 판정이 접근 상태와 Outbox를 같은 트랜잭션에 기록하는지 검증한다. 휴지통 상태 파일에도 반영되어 복원 뒤에도 격리가 유지되는지, `PURGED` 파일은 바꾸지 않는지, 버전 충돌 시 롤백 후 재처리되는지도 확인한다. [기존 File 도메인 테스트](../../tests/CloudSharp.Core.Tests/Domain/Files/FileTests.cs)
