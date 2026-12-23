# File 유즈케이스

CloudSharp Production v1에서 Mount 안의 파일을 조회하고 이름을 바꾸거나 옮기는 유즈케이스를 다룬다. 다운로드·미리보기·공유가 함께 쓰는 파일 접근 판정과, 악성 코드 검사 결과에 대한 대응(경고·제한·격리 단계, 재검사, 관리자 격리 해제)도 포함한다. 파일 생성은 Upload finalize가, 휴지통 이동·복원·영구 삭제는 [Trash 유즈케이스](trash-use-cases.md)의 TrashOperation이 맡으며, 이 문서는 그 경계만 정한다. [File 도메인 설계](../../.llm/domains/file.md) · [콘텐츠 API 설계](../../.llm/api/content-transfer.md#4-file) · [콘텐츠 테이블](../../.llm/database/content.md#files) · [File 도메인 코드](../../src/CloudSharp.Core/Domain/Files/File.cs) · [Folder 유즈케이스](folder-use-cases.md)

FL-01·FL-02는 Core 업무 로직, API DI 등록, 파일 조회·저장 repository를 갖췄다. `files` EF 모델도 있으며, HTTP endpoint와 오류 매핑은 남아 있다. [원문 접근 정책(FL-03)](#접근-판정-fl-03)은 공유 링크 생성(SH-02), 공개 grant 발급(SH-10), 공유 스트림 검사(SH-11)에 적용했다. FL-04·FL-05·FL-08은 Core 골격이 있다. FL-06·FL-07은 입력 검증과 Core 업무 로직을 갖췄고 API DI에 등록되어 있다. FL-07 해제 이벤트는 `FileWriter`가 수집한다. 관리자 HTTP endpoint·오류 매핑과 필수 감사 포트 구현은 후속 작업이다. FL-07의 착수 조건은 [후속 유즈케이스](../decisions/follow-up-use-cases.md#유즈케이스)에 있다. 검사 Worker는 후속 구현에서 연결한다. Folder 유즈케이스가 구현한 잠금·폴더 조회·조상 확인·이름 충돌 포트를 재사용하고, 아래 계약을 구현 기준으로 삼는다. 악성 대응 단계, 격리 해제, `FILES_PREVIEW` 권한, 태그·공유 경로는 기존 `.llm` 설계를 바꾼 결정이며, 반영한 설계 문서는 [선행 변경](#선행-변경)에 적었다.

## 공통 규칙

- `S`와 `M`은 [Folder 유즈케이스](folder-use-cases.md#공통-규칙)와 같고, `F`는 `M/files/{filePublicId}`다. 행위자는 활성 계정의 Session 사용자다. 설계상 MCP(`files:read`·`files:write`)도 허용 대상이지만 연결은 후속 작업이다.
- **인가.** `MountAuthorizationFilter`가 Mount 유효 권한을 확인하고, 유즈케이스는 `AuthorizedMountContext`를 받는다. 조회에는 `FILES_READ`, 변경에는 `FILES_WRITE`, 다운로드 grant 발급에는 `FILES_DOWNLOAD`, 원문 미리보기에는 새 권한 `FILES_PREVIEW`가 필요하다. 권한 부족은 미존재와 같은 404로 마스킹한다(`maskPermissionDenied: true`). 조회는 Space와 Mount가 `ACTIVE`·`ARCHIVED`일 때, 변경은 둘 다 `ACTIVE`일 때 허용한다. 파일별 ACL은 없다. [콘텐츠 권한 계약](../../contracts/permissions/README.md#콘텐츠전송-endpoint)
- **관리자.** FL-06·FL-07은 `/api/v2/admin/**`의 관리자 공통 정책(`SystemAdminSessionOnly`, 변경 사유 `reason` 필수, AuditEvent 기록)을 따른다. [관리자 API](../../.llm/api/admin-internal.md)
- **소속.** 파일 PublicId는 경로의 Mount 안에서만 해석한다. 다른 Mount·Space의 파일, 파일 자리에 넣은 폴더 PublicId, `parentFolderPublicId`에 넣은 파일 PublicId는 모두 미존재와 같은 404다.
- **이름.** 이름 규칙과 비교 이름은 Folder와 같으며, 파일과 폴더가 한 이름 공간을 공유한다. 확장자는 이름의 일부다. 확장자를 바꿔도 서버가 판별한 `mimeType`은 바뀌지 않는다.
- **물리 객체.** 이름 변경·이동·휴지통 처리는 `storage_object_key`를 바꾸지 않고 저장소 객체도 옮기지 않는다. 저장소 객체는 영구 삭제(PURGE)에서만 지운다. storage provider·key와 저장 경로는 응답·로그·오류에 노출하지 않는다.
- **수명 주기.** 파일 상태에 따라 아래 표처럼 처리한다.

| 파일 상태 | 상세(FL-01) | 부모 위치의 목록 | 변경(FL-02) | 접근 판정(FL-03) |
|---|---|---|---|---|
| `ACTIVE` | 200 | 표시 | 조상이 모두 `ACTIVE`이면 허용 | 조상이 모두 `ACTIVE`이면 악성 대응 단계로 판정 |
| `TRASHING` | 200 | `lifecycleStatus`와 함께 표시 | 409 | 409 |
| `TRASHED` | 200 | 표시하지 않음(휴지통 목록에서 조회) | 409 | 409 |
| `RESTORING` | 200 | `lifecycleStatus`와 함께 표시 | 409 | 409 |
| `PURGING`·`PURGED` | 404 | 표시하지 않음 | 404 | 404 |

표의 409는 `FILE_INVALID_STATUS`다. 파일이 `ACTIVE`여도 조상 폴더 중 하나가 `ACTIVE`가 아니면 변경과 접근 판정은 같은 409를 반환한다. 상세와 목록은 파일 자신의 상태만 보여 준다.

- **악성 판정.** 검사 상태 `PENDING`·`PASSED`·`FAILED`·`SKIPPED`는 접근을 막지 않는다. `MALICIOUS` 판정을 받았고 시스템 어드민이 해제하지 않은 파일(이하 미해제 탐지 파일)만, 스캔이 켜져 있을 때 현재 대응 단계에 따라 제한한다. 탐지 여부와 대응 단계는 상세·목록 조회와 이름 변경·이동을 막지 않는다. [악성 코드 대응](#악성-코드-대응)

## 유즈케이스 목록

| ID    | 유즈케이스            | 사용 주체  | API                                                                 | 행위자·조건                                       | 성공 결과                        |
| ----- | ---------------- | ------ | ------------------------------------------------------------------- | -------------------------------------------- | ---------------------------- |
| FL-01 | 파일 상세 조회         | API    | `GET F`                                                             | `FILES_READ`                                 | 200, 파일 상세와 ETag             |
| FL-02 | 파일 이름 변경·이동      | API    | `PATCH F`                                                           | `FILES_WRITE`, 활성 Space·Mount, 파일 `If-Match` | 200, 변경된 상세와 ETag            |
| FL-04 | 보안 검사 결과 반영 (내부) | Worker | 없음. `MALWARE_SCAN` 분석을 완료하는 Worker                                  | 시스템                                          | 검사 판정 기록과 Outbox             |
| FL-05 | 재검사 시작 (내부)      | API    | 없음. 새 `MALWARE_SCAN` 분석을 계획하는 흐름                                    | 시스템                                          | 검사 상태 `PENDING`              |
| FL-06 | 탐지 파일 조회 (관리자)   | API    | `GET /api/v2/admin/files`, `GET /api/v2/admin/files/{filePublicId}` | `SYSTEM_ADMIN`                               | 200, 파일 목록 또는 관리자 상세와 ETag   |
| FL-07 | 격리 해제 (관리자)      | API    | `POST /api/v2/admin/files/{filePublicId}/malware-release`           | `SYSTEM_ADMIN`, 파일 `If-Match`, `reason`      | 200, 해제된 관리자 상세와 ETag        |
| FL-08 | 스캔 중지 처리 (내부)    | Worker | 없음. 스캔을 끄는 설정 변경 뒤 Worker                                           | 시스템                                          | 대기 중인 검사 취소와 검사 상태 `SKIPPED` |

FL-03은 다운로드·미리보기·썸네일·공유가 함께 쓰는 [원문 접근 정책](#접근-판정-fl-03)의 식별자다. 별도 유즈케이스나 endpoint를 등록하지 않는다.

파일 생성·삭제 endpoint는 두지 않는다. 파일은 Upload finalize로만 생기고, 휴지통 이동·복원·영구 삭제는 `M/trash-operations`로만 한다. 파일 복사와 버전 관리는 Production v1 범위 밖이다. 구현은 기획서 로드맵에 맞춘다. FL-01·FL-02는 Folder·File metadata(P2-02), FL-04~FL-08은 파일 검사·격리(P3-04)와 함께 진행한다.

## 조회

- **FL-01 상세.** `filePublicId`, `spacePublicId`, `mountPublicId`, `parentFolderPublicId`(최상위는 null), `ancestors`, `name`, `sizeBytes`, `mimeType`, `checksum`, `lifecycleStatus`, `scan`(`status`), `accessStatus`, `preview`, `tags`, `createdAt`, `updatedAt`을 반환한다. Core는 SHA-256을 소문자 hex로 넘기고, API가 `{"algorithm": "SHA256", "value": base64url}`로 바꾼다. 서버가 checksum을 확정하지 않은 파일은 `checksum: null`이다. 내부 ID, 생성자, storage 정보는 반환하지 않는다. FL-02 응답도 같은 형식이다.
- **위치(`ancestors`).** 최상위 폴더부터 부모 폴더까지의 `{folderPublicId, name}` 배열이며, 규칙은 [Folder 상세](folder-use-cases.md#조회)와 같다. Mount 최상위 파일은 빈 배열이다. FL-01은 부모가 있을 때 부모의 조상 사슬을 한 번 더 읽고, FL-02는 상태 확인에 읽은 현재·목적지 사슬을 그대로 쓴다.
- **접근 상태.** `accessStatus`는 저장하지 않고 조회할 때 현재 스캔 설정으로 계산한다. 스캔이 켜져 있으면 미해제 탐지 파일은 단계에 따라 `WARNING`·`RESTRICTED`·`QUARANTINED`이고, 그 밖의 파일은 `AVAILABLE`이다. 스캔이 꺼져 있으면 모든 파일이 `AVAILABLE`이다. 해제된 탐지 파일은 `scan.status`가 `MALICIOUS`이면서 `accessStatus`가 `AVAILABLE`이다. 단계나 스캔 사용 여부를 바꾸면 같은 파일도 다음 조회부터 다른 값으로 보인다.
- **ETag.** 함께 읽은 파일 버전으로 ETag를 만든다. 버전은 이름·위치·수명 주기·검사 상태·격리 해제와 태그 집합(사용자 교체·자동 적용)이 바뀔 때만 오른다. 스캔 설정, 미리보기, Tag 정의의 변경·삭제·병합, 상위 폴더의 이름·위치는 버전에 반영되지 않는다. 따라서 이 ETag는 `If-Match`에만 쓰고 `If-None-Match` 조건부 조회에는 쓰지 않는다. 태그 전체 교체(`PUT F/tags`)도 이 ETag로 `If-Match`를 대조한다. [Tag 유즈케이스](tag-use-cases.md#파일-태그-전체-교체-tg-07)
- **표시 범위.** `PURGING`·`PURGED` 파일은 404다. `TRASHED` 파일은 휴지통 화면에서 상세를 보여 주도록 200으로 반환한다. 조상 폴더의 상태는 반영하지 않으므로 휴지통 처리 중인 폴더 아래의 파일도 자신의 상태로 보인다. 그런 파일의 원문 접근은 FL-03이 막는다.
- 조회에는 트랜잭션과 잠금을 쓰지 않는다. 파일 snapshot과 분석·태그 정보, 조상 사슬은 따로 읽으므로 그 사이의 변경이 섞일 수 있다. 응답의 버전과 파일 필드는 항상 같은 snapshot에서 나온다. 스캔 설정(사용 여부와 대응 단계)은 요청마다 한 번 읽는다.

### 목록 항목

목록(CT-01·CT-02)과 검색(CT-03·CT-04)의 파일 항목은 FL-01과 같은 규칙으로 `accessStatus`, `previewStatus`, `tags`를 계산한다. [Content 유즈케이스](content-use-cases.md#항목) · [항목 DTO](../../src/CloudSharp.Core/UseCases/Contents/Dtos/ContentEntryDto.cs)

- **파일 항목.** `entryType: FILE`, `publicId`, `parentFolderPublicId`, `name`, `sizeBytes`, `mimeType`, `lifecycleStatus`, `scanStatus`, `accessStatus`, `previewStatus`, `tags`, `updatedAt`을 담는다. 파일의 `updatedAt`은 이름·위치·수명 주기·검사 상태·격리 해제·태그 집합이 바뀐 시각이다. 그래서 검사가 끝나거나 태그가 바뀌면 `UPDATED_AT` 정렬에서 위치가 바뀐다. `SIZE` 정렬은 `sizeBytes`를 쓴다.
- **미리보기 상태.** `FilePreviewPolicy` 하나가 상세의 `preview`와 항목의 `previewStatus`를 계산한다. 표의 위에서부터 처음 맞는 조건을 쓴다. "반영된 결과"는 `files.latest_*_analysis_id`가 가리키는 결과다. 포인터는 실행 순서가 더 큰 `COMPLETED`·`PARTIAL` 결과로만 옮기므로, 재분석 중이거나 재분석이 실패해도 반영된 결과를 유지한다. "최신 분석"은 실행 순서가 가장 큰 실행이다. [FileAnalysis 공통 규칙](file-analysis-use-cases.md#공통-규칙)

| 조건 | `status` | `kind` |
|---|---|---|
| 파일이 `ACTIVE`가 아니거나, 스캔이 켜져 있고 미해제 탐지 파일이며 단계가 `RESTRICT`·`QUARANTINE` | `BLOCKED` | null |
| 반영된 `METADATA` 결과가 없고, 분석이 없거나 대기·진행 중 | `PENDING` | null |
| 반영된 `METADATA` 결과가 없고, 마지막 분석이 실패 | `FAILED` | null |
| 반영된 결과에 미리보기 종류가 없음 | `UNSUPPORTED` | null |
| 그 외 | `AVAILABLE` | 결과의 미리보기 종류 |

`thumbnailAvailable`은 `BLOCKED`가 아니고 반영된 `THUMBNAIL` 결과가 있을 때만 true다. 미리보기 종류는 `METADATA` 결과에 담는다. 종류 목록(`TEXT`·`IMAGE`·`PDF`·`AUDIO`·`VIDEO` 후보)과 HTML·SVG 같은 active content의 처리는 미리보기 설계에서 확정하며, active content는 기획서 보안 기준대로 inline으로 열지 않는다. FileAnalysis를 구현하기 전에는 반영된 결과가 없으므로, 접근 가능한 파일은 모두 `PENDING`이고 `thumbnailAvailable`은 false다.

- **태그.** 삭제되지 않은 연결 중 `ACTIVE` Tag에 연결된 것만 Tag 비교 이름과 PublicId 순서로 담는다. 사용자가 붙인 태그와 자동 태그(Magika 파일 유형)를 구분하지 않으며, 항목 필드는 `tagPublicId`, `name`, `color`다. [Tag 유즈케이스](tag-use-cases.md#공통-규칙)
- 파일이 하나라도 있는 페이지의 분석 정보와 태그는 그 페이지의 파일 ID 집합으로 한 번에 읽는다(`IFileAnnotationReader`). 스캔 설정도 그 페이지에서 한 번 읽는다. 빈 페이지와 폴더만 있는 페이지에서는 두 reader를 호출하지 않는다. 조회 결과에서 빠진 파일 ID에는 빈 분석 정보와 태그를 적용한다.

## 변경 흐름과 트랜잭션

FL-02는 [FD-05](folder-use-cases.md#변경-흐름과-트랜잭션)와 같은 순서로 처리하되, 파일에 맞게 다음 규칙을 적용한다.

1. **잠금.** 이름만 바꾸든 부모까지 바꾸든 Mount 행을 공유 잠금(`FOR SHARE`)으로 잠근다. 파일에는 하위 항목이 없어 순환이 생기지 않는다. 목적지 폴더의 이동과 휴지통 요청은 배타 잠금을 쓰므로 이 공유 잠금과 직렬화된다. 잠근 행으로 Mount의 Space 소속과 `ACTIVE` 상태를 다시 확인하고, 같은 트랜잭션에서 Space 상태도 다시 읽는다. 둘 중 하나가 보관 상태이면 409 `MOUNT_ARCHIVED` 또는 `SPACE_ARCHIVED`다.
2. **본문.** `name`, `parentFolderPublicId` 중 하나 이상이 필요하며 `name: null`은 400이다. `parentFolderPublicId`를 생략하면 현재 위치를 유지하고, null이면 Mount 최상위로, PublicId면 같은 Mount의 해당 폴더로 옮긴다. API는 생략과 null을 구분해 바인딩한다. 이름 형식은 트랜잭션 전에 검사한다.
3. **처리 순서.** 대상 파일 조회(404) → `If-Match` 대조(412) → 대상 파일과 현재 조상의 `ACTIVE` 확인(409 `FILE_INVALID_STATUS`) → 부모를 보냈으면 목적지 폴더 조회(404)와 목적지·조상의 `ACTIVE` 확인(409 `FOLDER_INVALID_STATUS`) → 변경 여부 판단 → 이름 충돌 확인 → 도메인 행위 → 저장 순서로 처리한다.
   - 상태 오류 코드는 문제가 된 리소스를 가리킨다. 대상 파일 쪽이면 `FILE_INVALID_STATUS`, 목적지 폴더 쪽이면 `FOLDER_INVALID_STATUS`다. 파일 이동에는 순환 검사가 없다.
   - 악성 탐지 여부와 대응 단계는 변경을 막지 않는다. 탐지 파일도 이름을 바꾸거나 옮길 수 있으며, 접근 제한은 그대로 유지된다.
4. **이름 충돌.** 목적지 위치에 비교 이름이 같은 (a) `ACTIVE`·`TRASHING`·`RESTORING` 파일·폴더나 (b) 만료 전 `ACTIVE` 업로드 예약이 있으면 409 `FILE_NAME_CONFLICT`다. 자기 자신은 제외하므로 대소문자만 바꾸는 변경은 성공한다. 저장 시 `ux_entries_parent_name_live` 위반(`CONTENT_NAME_CONFLICT`)도 같은 오류로 바꾼다. (b) 확인은 Upload 구현과 함께 연결한다.
5. **저장과 응답.** `File.UpdateNameAndParent`가 이름과 부모를 함께 검증하고, 실제로 바뀐 경우에만 버전과 `updatedAt`을 한 번 올린다. 조회 때 관찰한 버전을 낙관적 동시성 원본 값으로 저장한다. 이름과 위치가 그대로인 요청은 저장하지 않고 현재 ETag와 함께 200을 반환한다. 응답은 FL-01 형식이며, 미리보기·태그는 같은 트랜잭션에서 읽는다. 도메인의 `FileRenamed`·`FileMoved` 이벤트는 Outbox를 구현한 뒤 바뀐 항목마다 같은 트랜잭션에 기록한다.
6. **확장자 정책.** 업로드에서 차단하는 확장자로 이름을 바꾸면 그 정책을 우회할 수 있다. 그래서 FL-02도 업로드 생성과 같은 파일명 안전 정책(`Policies/FileSafety`)을 최종 이름에 적용한다. 차단 목록과 오류 코드는 Upload 유즈케이스에서 정한다. 그 전까지 FL-02는 공통 이름 규칙만 적용한다.

## 접근 판정 (FL-03)

[FileSourceAccessPolicy](../../src/CloudSharp.Core/Policies/FileSafety/FileSourceAccessPolicy.cs)는 호출자가 전달한 파일 snapshot, 용도, 스캔 설정으로 원문과 파생 결과의 접근을 판정하는 순수 정책이다. 포트 호출과 인가·식별자 대조는 호출자가 맡는다.

1. **호출자의 조회와 대조.** 호출자는 `IFileAccessReader`(RP-39)로 파일·조상·Space·Mount 상태를 한 번에 읽는다. 인가된 요청은 Mount 내부 ID와 파일 PublicId로 조회하고 `AuthorizedMountContext`의 Space·Mount 소속과 요청 PublicId를 대조한다. grant 스트림은 내부 ID로 조회해 grant의 `FileId`와 `FilePublicId`를 모두 대조한다. 불일치는 `RESOURCE_NOT_FOUND`로 처리한다. 사용자 grant는 발급 시점의 권한을 기준으로 한다.
2. **범위.** 정책은 snapshot이 없거나, 파일이 `PURGING`·`PURGED`이거나, 최신 Space·Mount 중 하나라도 `ACTIVE`·`ARCHIVED`를 벗어나면 `RESOURCE_NOT_FOUND`를 반환한다. 보관된 Space·Mount의 파일도 내려받을 수 있다.
3. **파일 상태.** 파일이 `ACTIVE`가 아니면 `FILE_INVALID_STATUS`다.
4. **조상.** 부모부터 최상위까지 모든 폴더가 `ACTIVE`여야 하며, 아니면 `FILE_INVALID_STATUS`다. 폴더 휴지통 요청은 루트만 즉시 `TRASHING`으로 바꾸고 하위 파일은 Worker가 나중에 처리한다. 이 확인이 없으면 요청 직후에도 하위 파일을 내려받을 수 있다.
5. **악성 대응.** 호출자는 2~4단계의 상태 확인에 통과한 경우에만 `IMalwareScanPolicyReader`(RP-40)로 설정을 한 번 읽는다. 정책은 [대응 단계 표](#악성-코드-대응)에 따라 `DOWNLOAD`는 `File.CanDownload`, `PREVIEW`·`THUMBNAIL`은 `File.CanPreview`, `SHARE`는 `File.CanShare`를 적용한다. 공유 링크를 통한 다운로드·미리보기도 `SHARE` 규칙을 적용한다.
6. **결과.** `FileAccessTarget`은 파일 내부 ID·PublicId, Space·Mount 내부 ID, 이름, 크기, MIME, SHA-256, storage provider·key, 버전, 부모부터 최상위까지의 조상 폴더 ID 목록, 접근 상태와 악성 경고 여부를 담는다. 스캔이 켜져 있고 미해제 탐지 파일의 접근을 허용했을 때만 경고가 true다. storage 정보는 Core와 Infrastructure 안에서만 쓴다. 호출자는 폴더 링크의 공유 root가 조상 목록에 포함되는지 확인한다.

- 저장소 객체의 존재 확인과 열기는 호출자가 storage port로 처리한다. FL-03은 DB에 기록된 상태와 스캔 설정만 판정한다.
- 판정에는 트랜잭션과 잠금을 쓰지 않는다. 판정 직후 커밋된 휴지통 요청, 탐지, 스캔 설정 변경이 이미 시작된 응답을 끊지는 않는다. 다만 스트림은 Range 요청마다 FL-03을 다시 거치므로 다음 요청부터 새 상태로 판정한다.
- 공유 링크 생성은 정책 오류를 그대로 반환한다. 공개 grant 발급은 접근 거부를 `SHARE_ITEM_NOT_FOUND`로, 공유 스트림은 `DOWNLOAD_FILE_UNAVAILABLE`로 가린다. 조회 장애는 그대로 전파한다.
- HTTP 변환은 호출자가 한다. 인가된 사용자 경로는 409를 그대로 반환한다. 이 사용자는 FL-01로 이미 같은 상태를 볼 수 있으므로 숨길 정보가 없다. grant와 공개 공유 경로는 각 계약에 따라 404로 마스킹한다.

## 악성 코드 대응

바이러스 스캔은 선택 기능이며, 정책은 [바이러스 스캔 정책](../decisions/virus-scan-policy.md) 결정을 따른다. 시스템 어드민이 스캔 사용 여부와 시스템 전체에 하나인 대응 단계를 정하며, 설치 직후에는 스캔이 꺼져 있고 대응 단계는 `WARN`이다. 두 설정의 조회·변경은 시스템 설정을 다루는 관리자 기능이 맡고, 파일 쪽은 현재 값을 읽어 판정과 표시에만 쓴다.

- **스캔이 꺼져 있을 때.** 새로 올라온 파일은 검사 상태 `SKIPPED`로 생기고 `MALWARE_SCAN`을 계획하지 않으므로 FL-04·FL-05가 실행되지 않는다. 스캔을 끄면 FL-08이 대기 중인 검사를 취소한다. 대응 단계도 적용하지 않으므로, 이 문서에서 미해제 탐지 파일에 거는 제한과 경고는 모두 스캔이 켜져 있을 때만 적용된다. 판정은 그대로 남는다.
- **다시 켤 때.** 새로 올라오는 파일만 검사하며, `SKIPPED` 파일은 소급해서 검사하지 않는다. 탐지 파일의 제한은 바로 돌아온다.
- **적용 시점.** 스캔 설정은 판정 시점이 아니라 접근할 때마다 적용하므로, 바꾸면 이미 탐지된 파일에도 바로 적용된다. 그래서 파일에는 검사 판정과 격리 해제 시각만 저장한다. 현재 설정은 짧은 캐시를 거쳐 읽으므로, 바꾼 직후 캐시 TTL 동안은 이전 값이 쓰일 수 있다.

아래 표는 스캔이 켜져 있을 때 미해제 탐지 파일에만 적용한다.

| 단계 | 다운로드 | 미리보기·썸네일 | 공유 링크 생성·공개 접근 | 상세·목록 표시 |
|---|---|---|---|---|
| `WARN`(경고) | 허용하고 경고를 함께 반환 | 허용 | 허용 | `accessStatus: WARNING` |
| `RESTRICT`(제한) | 허용하고 경고를 함께 반환 | 409 `FILE_MALWARE_RESTRICTED` | 409 `FILE_MALWARE_RESTRICTED` | `RESTRICTED`, 썸네일 숨김 |
| `QUARANTINE`(격리) | 409 `FILE_QUARANTINED` | 409 `FILE_QUARANTINED` | 409 `FILE_QUARANTINED` | `QUARANTINED`, 썸네일 숨김 |

서버는 다운로드 전에 사용자 확인을 요구하지 않는다. 클라이언트는 `accessStatus`가 `WARNING`·`RESTRICTED`인 파일을 내려받기 전에 경고 창을 띄우도록 권장한다.

시스템 어드민이 해제한 파일은 어느 단계에서도 제한하지 않는다. 판정(`MALICIOUS`)은 그대로 남아 이력과 표시에 쓰이며, 해제는 `MALICIOUS` 판정에만 붙는다.

### 보안 검사 결과 반영 (FL-04)

`MALWARE_SCAN` 분석을 완료하는 Worker 유즈케이스(FA-02)가 같은 트랜잭션에서 판정을 파일에 기록한다. 분석 완료, File 갱신, 악성 탐지 감사와 Outbox 기록은 함께 커밋되거나 함께 취소된다. [FileAnalysis 도메인](../../.llm/domains/file-analysis.md) · [FileAnalysis의 `MALWARE_SCAN`](file-analysis-use-cases.md#malware_scan)

- **판정 매핑.** 정상이면 `MarkScanPassed`, 재시도를 모두 소진했거나 다시 시도하지 않는 기술적 실패이면 `MarkScanFailed`, 악성이면 `MarkScanMalicious`를 호출한다. 크기 한도·암호화로 끝까지 검사하지 못한 부분 성공은 악성이면 `MarkScanMalicious`, 아니면 `MarkScanFailed`다. 판정만 기록하고, 접근 제한은 FL-03이 현재 단계로 계산한다.
- **대상 상태.** 검사는 `PENDING` 상태에서만 끝낼 수 있다. 파일이 `TRASHING`·`TRASHED`·`RESTORING`·`PURGING`이어도 판정을 기록하므로, 휴지통에서 복원한 파일도 판정을 유지한다. 파일이 `PURGED`이거나 이미 삭제됐거나 Space가 `DELETING`·`DELETED`이면 파일은 바꾸지 않고 분석만 종료한다. 사용자 쓰기가 아니므로 Space·Mount가 보관 상태여도 기록한다.
- **잠금과 동시성.** 트리 구조가 바뀌지 않으므로 Mount 잠금은 쓰지 않는다. RP-39 `FindByIdAsync`로 파일과 Space 상태를 읽고 관찰한 버전으로 저장한다. 사용자 변경이나 휴지통 batch와 버전이 충돌하면 롤백한 뒤 같은 검사 결과로 반영 트랜잭션만 다시 시도하고, 그래도 충돌하면 [Worker가 해당 그룹의 실패를 DLQ에 격리한다](../adr/outbox-worker.md#장애별-동작). 재전달된 job은 분석이 이미 완료된 것을 확인하고 아무것도 바꾸지 않는다.
- **버전.** 판정을 기록하면 파일 버전과 `updatedAt`이 오른다(현재 도메인 동작). 상세의 `scan`·`accessStatus`가 바뀌기 때문이다. 그래서 업로드 직후 받은 ETag로 변경을 보내면 412가 될 수 있다. 이때 클라이언트는 FL-01로 ETag를 다시 받는다.
- **악성 탐지 감사.** `PENDING → MALICIOUS` 전이에만 [RP-107](../repositories/file-analysis-repositories.md#악성-탐지-감사-rp-107)로 시스템 감사 한 건을 등록한다. 부분 성공도 포함한다. 감사 실패 시 반영을 롤백하고 경보를 보낸다. 충돌 뒤 재시도와 중복 전달로 감사가 늘지 않아야 한다.
- **후속 처리.** `FileScanPassed`·`FileScanFailed`·`FileMalwareDetected` 이벤트를 Outbox에 기록한다. 탐지는 감사 이벤트와 알림(업로더, Space 소유자·관리자, 시스템 어드민)의 대상이다. `FileScanFailed`는 시스템 관리자에게 알린다. 세 이벤트 모두 `file.scan.changed`로 화면을 갱신한다. 기존 grant와 공유 링크는 지우지 않아도 FL-03이 단계에 따라 거부한다.

### 재검사 시작 (FL-05)

- [FA-06·08](../repositories/file-analysis-repositories.md#계획과-재시도의-트랜잭션)이 RP-39로 파일 항목과 Space를 잠근 뒤 읽어 넘긴 파일을 쓴다. FA-06은 먼저 Mount도 공유 잠금한다. 같은 트랜잭션에서 `File.RequestRescan`으로 검사 상태를 `PENDING`으로 되돌리고 버전과 `updatedAt`을 올린다. 새 실행과 [재시도 감사](../repositories/file-analysis-repositories.md#재시도-감사-rp-106)를 함께 저장한다.
- 재검사는 Mount 범위 권한 `FILES_REANALYZE`를 가진 사용자(FA-06)나 시스템 어드민(FA-08)이 실패한 최신 검사 실행을 다시 시도할 때 시작한다. 주기적인 자동 재검사는 없다. 일시적 실패의 자동 재시도는 파일을 `PENDING`에 둔 채 이어지므로 FL-05를 거치지 않는다. [FileAnalysis 실패 조회와 재시도](file-analysis-use-cases.md#실패-조회와-재시도-fa-0508)
- 기술적 실패(`FAILED`) 파일만 재검사한다. `MALICIOUS` 파일을 `PENDING`으로 되돌리면 검사가 끝날 때까지 제한이 풀리므로, 재검사하지 않고 격리 해제(FL-07)로 처리한다. `PASSED`·`SKIPPED` 파일과 `PURGING`·`PURGED` 파일도 재검사하지 않는다. 스캔이 꺼져 있으면 재검사를 시작하지 않는다.
- 재검사 중(`PENDING`)에는 다른 검사 대기 파일처럼 접근을 허용하며, 검사가 끝나면 FL-04가 새 판정을 기록한다.

### 관리자 조회와 격리 해제 (FL-06·FL-07)

- **FL-06 조회.** `GET /api/v2/admin/files`는 검사 상태(`scanStatus`, 기본 `MALICIOUS`)와 해제 여부(`released`)로 거른 파일을 Space 구분 없이 반환한다. 삭제 중이거나 삭제된(`DELETING`·`DELETED`) Space의 파일은 목록에서 뺀다. 생성 시각 내림차순, PublicId 순으로 정렬한 cursor 페이지다. 항목은 `filePublicId`, `spacePublicId`, `mountPublicId`, `name`, `sizeBytes`, `lifecycleStatus`, `scanStatus`, `malwareReleasedAt`, `createdAt`이다. `GET /api/v2/admin/files/{filePublicId}`는 FL-01 상세에 `malwareReleasedAt`을 더한 관리자 상세를 파일 ETag와 함께 반환한다. `PURGING`·`PURGED` 파일은 404다. 상세는 Space 상태와 관계없이 반환하므로, 목록에서 빠진 파일도 PublicId로 상세를 열어 FL-07에 쓸 ETag를 받을 수 있다.
- **FL-07 해제.** `POST /api/v2/admin/files/{filePublicId}/malware-release`는 `reason`(필수)과 파일 `If-Match`를 받는다. 트랜잭션에서 파일을 읽어 버전을 대조하고, `File.ReleaseMalware`로 해제 시각을 기록한다. 버전이 오르며 응답은 관리자 상세 형식이다.
  - `MALICIOUS`가 아닌 파일은 409 `FILE_INVALID_STATUS`다. 현재 ETag로 이미 해제된 파일을 다시 해제하면 저장하지 않고 200을 반환한다. 휴지통에 있는 파일도 해제할 수 있다. 해제 취소는 두지 않으며, 잘못 해제한 파일은 휴지통·영구 삭제로 처리한다.
  - 트리 구조가 바뀌지 않으므로 Mount 잠금은 쓰지 않으며, Space·Mount가 보관 상태이거나 Space가 삭제 중이거나 삭제됐어도(`DELETING`·`DELETED`) 허용한다. 실제 해제 시 `File.ReleaseMalware`가 남긴 `FileMalwareReleased`를 공통 수집 경로로 저장한다. 해제와 사유는 [감사 포트](#core-구현-계약)가 같은 트랜잭션에서 AuditEvent에 기록한다. 업로더에게 해제 알림을 저장하고 `file.scan.changed`를 보낸다.

### 스캔 중지 처리 (FL-08)

- 스캔을 끄는 설정 변경 뒤 Worker가 스캔을 끈 시각보다 먼저 계획된 대기·진행 중 `MALWARE_SCAN` 분석과 그 파일을 batch로 읽는다. 기준 시각으로 거르므로, 처리 중에 스캔을 다시 켜도 그 뒤에 계획된 검사는 건드리지 않는다.
- 파일마다 `File.SkipScan`으로 `PENDING`을 `SKIPPED`로 바꾸고, 같은 트랜잭션에서 해당 분석을 `CancelMalwareScan`으로 취소한다. 버전과 `updatedAt`이 오른다. 취소한 분석은 `FAILED`와 `ANALYSIS_SCAN_DISABLED`로 남고 다시 시도하지 않는다. 이 batch는 FileAnalysis의 FA-04가 반복한다.
- 진행 중이던 검사가 늦게 끝나면 분석이 이미 취소됐으므로 결과를 버리고 파일을 바꾸지 않는다. 버전이 충돌하면 FL-04와 같이 롤백한 뒤 다시 처리한다. 스캔을 끈 직후 계획된 검사가 끈 시각보다 늦어 취소되지 않는 경우는 [FileAnalysis 동시성](file-analysis-use-cases.md#동시성)에 있다.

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

필터의 확인 순서와 도메인 불변 조건 위반(`CONTENT_INVALID_STATE`)의 409 `REQUEST_CONFLICT` 변환은 Folder와 같다. FL-03을 쓰는 인가된 사용자 경로는 위 표에 더해 미해제 탐지 파일에 단계에 따라 409 `FILE_QUARANTINED`·`FILE_MALWARE_RESTRICTED`를 반환한다. 관리자 유즈케이스는 관리자 공통 정책을 따르며, 대상 파일이 없거나 `PURGING`·`PURGED`이면 404, ETag 불일치는 412, `If-Match` 누락은 428이다. [Folder 오류 계약](folder-use-cases.md#오류-계약)

## 생성·휴지통·전송과의 경계

- **생성(Upload finalize).** finalize는 공유 잠금 안에서 대상 폴더와 조상이 `ACTIVE`인지, 이름이 충돌하지 않는지 확인한다. 그다음 `File.Create`에 Space·Mount·대상 폴더의 내부 ID, 업로드 요청자, 예약 이름, storage provider와 최종 key, 실제 크기, 서버가 판별한 MIME, 서버가 확인한 SHA-256(없으면 null), `IClock.UtcNow`를 넘긴다. 파일은 `ACTIVE` 상태, 해제 없음, 버전 1로 생기며, 검사 상태는 스캔이 켜져 있으면 `PENDING`, 꺼져 있으면 `SKIPPED`다. 같은 트랜잭션에서 예약 소비, Space 예약량의 사용량 전환, Upload 완료, `FileCreated` Outbox를 기록한다. 이 이벤트로 Worker가 `MALWARE_SCAN`·`METADATA` 분석을 계획하고, `THUMBNAIL`은 `METADATA` 결과의 미리보기 종류가 `IMAGE`·`VIDEO`일 때 계획한다. LLM 기반 `AI_METADATA` 분석은 v1에서 뺐다. 검사 상태가 `SKIPPED`이거나 계획할 때 스캔이 꺼져 있으면 `MALWARE_SCAN`은 계획하지 않는다. [업로드 파이프라인](../../.llm/pipeline/upload.md) · [분석 계획](file-analysis-use-cases.md#분석-계획-fa-01)
- **휴지통.** 단일 파일도 비동기 TrashOperation으로 처리하며 [Trash 유즈케이스](trash-use-cases.md)가 맡는다.
  - TRASH 요청은 대상과 조상이 `ACTIVE`인지 확인하고 `BeginTrash`로 즉시 `TRASHING`을 만든다. 이후 Worker가 `MarkTrashed`를 호출한다.
  - RESTORE는 목적지를 생략하면 원래 부모로, null이면 Mount 최상위로 복원한다. 요청에서 FL-02의 위치 확인과 이름 충돌 규칙을 그대로 쓰며, 원래 부모가 휴지통에 있으면 409 `FOLDER_INVALID_STATUS`, 이름이 충돌하면 자동으로 바꾸지 않고 409 `TRASH_RESTORE_NAME_CONFLICT`다. 통과하면 `BeginRestore`로 `RESTORING`을 만들고, Worker가 `MarkRestored`로 `ACTIVE`로 바꾼다.
  - 파일에는 하위 항목이 없으므로 파일 대상 요청은 Mount 공유 잠금을 쓰며, 폴더 대상 요청의 배타 잠금과 직렬화된다. [TrashOperation 도메인](../../.llm/domains/trash-operation.md)
- **영구 삭제.** PURGE 요청은 `BeginPurge`로 `PURGING`을 만든다. Worker는 저장소 객체와 썸네일 같은 파생 자산을 먼저 지우고(이미 없으면 성공으로 본다), 그다음 트랜잭션에서 `MarkPurged`와 Space 사용량 차감을 함께 기록한다. 삭제에 실패하면 파일은 `PURGING`에 남고, 작업은 `TRASH_STORAGE_DELETE_FAILED`로 실패해 재시도 대상이 된다. Mount·Space 사용량은 `PURGED`가 될 때까지 휴지통 파일의 크기를 포함한다. 대상 공유 링크는 같은 batch에서 폐기하고, 메타데이터 행은 `purged_at`에서 30일 뒤 그 파일을 대상으로 한 공유 링크 행을 먼저 지운 다음 정리한다. [Share Link 유즈케이스](share-link-use-cases.md#대상-영구-삭제에-따른-폐기-sh-13)
- **다운로드.** Download 유즈케이스가 맡으며 FL-03을 다음과 같이 사용한다. [다운로드 파이프라인](../../.llm/pipeline/download.md) · [DownloadGrant 도메인](../../.llm/domains/download-grant.md)
  - 발급(`POST F/download-grants`, `FILES_DOWNLOAD`)은 FL-03, 저장소 객체 존재 확인, Redis grant 저장 순서로 처리한다. 미해제 탐지 파일을 허용하면 응답에 경고를 담는다. 서버는 사용자 확인을 요구하지 않으며, 경고 창은 클라이언트에 권장한다.
  - 저장소 객체가 없으면 경고 로그와 지표를 남기고 409 `DOWNLOAD_FILE_UNAVAILABLE`(내부 `FILE_STORAGE_MISSING`)을 반환하도록 제안한다. 요청자는 FL-01로 파일을 볼 수 있으므로 404로 숨길 이유가 없다.
  - 스트림(`GET /public/v2/downloads/{downloadToken}`)은 Range 요청마다 FL-03을 다시 거치고, 판정 실패는 404로 숨긴다. `Content-Disposition`에는 요청 시점의 이름을, `Content-Type`에는 저장된 MIME(없으면 `application/octet-stream`)을 쓴다.
  - 스트림의 `ETag`·`If-Range` 검증값은 파일 버전이 아니라 바이트에 묶인 값(SHA-256, 없으면 파일 PublicId와 크기)으로 만든다. 파일 버전은 이름 변경으로도 바뀌므로, 버전을 쓰면 이어받기 중 이름이 바뀔 때 206 대신 전체 200을 다시 보내게 된다.
  - grant 응답은 재생할 수 없는 secret이다. 그래서 같은 `Idempotency-Key`로 재시도하면 항상 409 `SECRET_RESPONSE_NOT_REPLAYABLE`이 되고 새 키가 필요하다. 발급에는 부수 효과가 없으므로 이 endpoint에 멱등 키를 요구할지 Download 설계에서 다시 검토한다. 같은 이유로 공개 공유 grant는 멱등 키를 받지 않는다. [Share Link 기본값 11](share-link-use-cases.md#공유-기본값)
- **미리보기·썸네일.** `GET F/preview`는 새 Mount 범위 권한 `FILES_PREVIEW`를 요구한다. 원문 바이트를 inline으로 보내므로 `FILES_READ`와 분리했다. FL-03(`PREVIEW`)과 미리보기 상태로 응답한다. `AVAILABLE`이면 200과 미리보기용 grant, `PENDING`이면 202, `UNSUPPORTED`·`FAILED`이면 409 `PREVIEW_UNSUPPORTED`를 반환하고, `BLOCKED`이면 FL-03의 오류를 반환한다. `GET F/thumbnail`은 원문이 아닌 작은 파생 이미지라서 `FILES_READ`만 요구하고, FL-03(`THUMBNAIL`) 통과와 `thumbnailAvailable`을 확인한다. 썸네일이 없으면 404 `THUMBNAIL_NOT_AVAILABLE`이다. 두 endpoint 모두 storage key를 노출하지 않는다.
- **공유.** [Share Link 유즈케이스](share-link-use-cases.md)가 맡는다. 공유 링크의 생성·관리 경로는 `M/share-links`이며, 대상이 속한 Mount의 유효 권한으로 평가한다. 파일 대상 링크의 생성과 공개 접근은 FL-03(`SHARE`)을 쓰므로, `WARN` 단계에서는 허용되고 `RESTRICT`·`QUARANTINE` 단계에서는 거부된다. 폴더 대상 링크로 파일을 내려받을 때는 FL-03이 반환한 조상 목록에 공유 root가 있는지 확인한다.
  - **링크의 권한.** 다운로드·미리보기를 허용하는 링크를 만들거나 바꾸거나 다시 켜는 요청자는 그 Mount의 `FILES_DOWNLOAD`·`FILES_PREVIEW`를 가져야 하며, 없으면 403이다. 링크는 Space의 리소스이므로 공개 접근 때 생성자의 권한을 다시 보지 않는다. [Share Link 기본값 1·2](share-link-use-cases.md#공유-기본값)
  - **방문자 경고.** `WARN` 단계의 미해제 탐지 파일은 공개 파일 항목과 공개 grant 응답의 `malwareWarning: true`로 알리고, 클라이언트가 내려받기 전에 경고를 보여 준다. `RESTRICT`·`QUARANTINE` 단계의 탐지 파일은 폴더 링크의 목록에 남지만 다운로드·미리보기 가용 값이 false다. [공개 항목](share-link-use-cases.md#공개-항목-기본값-9)
  - **공개 오류.** 링크 수준의 실패는 404 `SHARE_NOT_FOUND`, 폴더 링크 안에서 파일을 내보낼 수 없으면 404 `SHARE_ITEM_NOT_FOUND`로 숨긴다. [공개 공유 API](../../.llm/api/sharing-public.md)
- **태그.** 태그 교체 경로를 `PUT M/files/{filePublicId}/tags`로 옮긴다. Mount 필터가 `FILES_READ`를 확인하고, Space 권한 `TAGS_MANAGE`를 함께 요구한다. 태그 정의(`S/tags`)는 특정 Mount에 속하지 않으므로 Space 경로에 남는다. 교체와 자동 태그 적용은 [Tag 유즈케이스](tag-use-cases.md)가 맡는다. 둘 다 태그 집합이 바뀌면 `File.MarkTagsChanged`로 파일 버전과 `updatedAt`을 올리며, 교체는 파일 ETag로 `If-Match`를 대조한다. 자동 태그는 `METADATA` 분석이 Magika로 판별한 파일 유형 그룹을 붙인 것이며, 분석 결과를 반영하는 트랜잭션이 붙이고 사용자 태그와 구분하지 않는다. 이 문서는 태그를 읽어 표시만 한다. [Tag 도메인](../../.llm/domains/tag.md)

## Core 구현 계약

| 구성 요소 | 입력 | 결과 |
|---|---|---|
| `GetFileUseCase` (FL-01) | `GetFileQuery(Mount, FilePublicId)` | `FileResultDto(File, Version)` |
| `UpdateFileUseCase` (FL-02) | `UpdateFileCommand(Mount, FilePublicId, ExpectedVersion, FileNameChange?, FileParentChange?)` | `FileResultDto` |
| `FileSourceAccessPolicy.Evaluate` (FL-03) | `FileAccessReadSnapshot?`, `FileAccessPurpose`, `MalwareScanPolicy` | `Result<FileAccessTarget>` |
| `FilePreviewPolicy` | 파일 상태, `MalwareScanPolicy`, 반영된 `METADATA`·`THUMBNAIL` 결과와 최신 분석 상태 | `FilePreviewDto(Status, Kind, ThumbnailAvailable)` |
| `ApplyMalwareScanResultStep` (FL-04) | 파일 내부 ID, 완료 판정(`PASSED`·`FAILED`·`MALICIOUS`) | 처리 결과 |
| `StartMalwareRescanStep` (FL-05) | 파일 내부 ID | 처리 결과 |
| `ListAdminFilesUseCase` (FL-06) | `ListAdminFilesQuery(Admin, ScanStatus, Released, Cursor, Limit)` | `AdminFilePageDto` |
| `GetAdminFileUseCase` (FL-06) | `GetAdminFileQuery(Admin, FilePublicId)` | `AdminFileResultDto(File, MalwareReleasedAt, Version)` |
| `ReleaseFileMalwareUseCase` (FL-07) | `ReleaseFileMalwareCommand(Admin, FilePublicId, ExpectedVersion, Reason)` | `AdminFileResultDto` |
| `CancelPendingMalwareScansStep` (FL-08) | 스캔을 끈 시각, batch 크기 | 처리한 검사 수 |

- `Mount`는 `AuthorizedMountContext`이고, `Admin`은 `SYSTEM_ADMIN` Session의 인증 결과를 담는 기존 `AuthorizedAdminContext`다. 관리자 파일 목록의 기본 한도는 50이고 허용 범위는 1~100이다.
- `FileDto`는 FL-01의 필드를 담는다. `scan`은 `FileScanDto(Status)`이고, `accessStatus`는 계산값 `FileAccessStatus`(`AVAILABLE`·`WARNING`·`RESTRICTED`·`QUARANTINED`)다. `preview`는 `FilePreviewDto`, `tags`는 기존 `FileTagDto` 목록이고, `ancestors`는 Folder와 같은 `ContentAncestorDto` 목록이다. `FilePreviewStatus`는 `PENDING`·`AVAILABLE`·`UNSUPPORTED`·`FAILED`·`BLOCKED`다.
- 변경 값 객체는 Folder와 의미가 같다. 생략한 값은 유지하고, `FileParentChange.Value`가 null이면 최상위로 옮긴다.
- FL-03의 `FileSourceAccessPolicy`는 도메인의 `FileAccessPolicy`와 다른 구성 요소다. 도메인 정책은 검사 판정·해제 시각·스캔 설정으로 `accessStatus`만 계산하고, FL-03은 그 값에 파일·조상·Space·Mount 상태와 용도를 더해 원문 접근을 판정한다.
- FL-04·FL-05·FL-08은 FileAnalysis·Worker 유즈케이스 안의 단계로 구현하며 별도 유즈케이스로 등록하지 않는다. FL-04는 분석 실행(FA-02), FL-05는 분석 재시도(FA-06·08), FL-08은 스캔 중지 처리(FA-04)가 부른다. [FileAnalysis 유즈케이스](file-analysis-use-cases.md#core-구현-계약) FL-03도 HTTP에 직접 연결하지 않는다. API DI에는 FL-01·FL-02와 FL-06·FL-07을 `AddLoggedUseCase`로 등록한다.

포트 이름은 구현할 때 조정할 수 있지만 책임은 다음과 같이 나눈다.

| 포트 | 책임 |
|---|---|
| `IFileReader` | Mount 내부 ID와 파일 PublicId로 `File`과 부모 PublicId를 담은 독립 snapshot을 반환한다. 범위 밖이거나 폴더이면 null이다. |
| `IFileWriter` | 관찰한 버전을 원본 값으로 `directory_entries`·`files`의 변경을 등록한다. 새 파일 등록은 Upload finalize가 쓴다. [도메인 이벤트 수집](../adr/outbox-worker.md#이벤트-수집과-적재) 후 저장과 커밋은 호출자가 맡는다. |
| `IFileAnnotationReader` | 파일 ID 집합에 대해 반영된 `METADATA`·`THUMBNAIL` 결과, 최신 분석 상태, 활성 태그를 반환한다. FL-01·FL-02와 목록·검색이 함께 쓴다. FileAnalysis와 Tag를 구현하기 전에는 빈 값을 반환한다. |
| `IFileAccessReader` | 파일 PublicId(Mount 범위)나 내부 ID로 파일, 조상 사슬의 상태, Mount·Space 상태를 함께 읽는다. FL-04는 내부 ID로 읽고 FL-05는 호출자가 파일 항목과 Space를 잠근 뒤 읽은 값을 사용한다. |
| `IMalwareScanPolicyReader` | 시스템 설정의 스캔 사용 여부와 대응 단계를 반환한다. 접근 판정, 조회 projection, 파일 생성이 요청마다 한 번 읽으며, Infrastructure가 짧게 캐시한다. TTL 값은 Infrastructure 설계에서 정한다. |
| `IScanPendingFileReader` | FL-08을 위해 기준 시각보다 먼저 계획된 대기·진행 중 `MALWARE_SCAN` 분석의 파일을 batch로 읽는다. |
| `IAdminFileReader` | FL-06 목록에서 Space 구분 없이 검사 상태·해제 여부로 거른 파일 페이지를 반환한다. 목록에서 삭제 중이거나 삭제된 Space의 파일은 뺀다. FL-06 상세와 FL-07은 Mount 범위 없이 파일 PublicId로 조회한다. |
| `IFileAnalysisAuditWriter` | FL-04의 악성 전이와 FA-06·08의 수동 재시도를 각각 업무 트랜잭션에 등록한다. [확정 계약과 남은 작업](../repositories/file-analysis-repositories.md#남은-연동-작업) |
| `IFileMalwareReleaseAuditWriter` | FL-07의 해제를 시스템 어드민, 사유, 대상 파일과 함께 현재 트랜잭션의 AuditEvent로 등록한다. |

Folder의 `IContentTreeLock`, `ISpaceAuthorizationReader`, `IFolderReader`, `IFolderAncestryReader`, `IContentNameConflictReader`와 공통 `IUnitOfWork`, `ITransactionExecutor`, `IClock`을 재사용한다. 각 포트의 PostgreSQL 저장소 계약은 [File Repository](../repositories/file-repositories.md)에 있다. [Folder 변경 구현](../../src/CloudSharp.Core/UseCases/Folders/MetadataUpdates/UpdateFolderUseCase.cs) · [Repository 공통 계약](../repositories/persistence-repositories.md)

## 선행 변경

- **도메인.** `File`에 `UpdateNameAndParent`를 추가한다. `Folder`처럼 이름과 부모를 함께 검증하고 버전을 한 번만 올린다.
  - 저장하던 `AccessStatus`를 없애고 격리 해제 시각 `MalwareReleasedAt`을 둔다. 해제는 `MALICIOUS` 판정에만 붙는다. 접근 상태는 `File`이 스캔 설정을 받아 계산한다.
  - 검사 상태에 `SKIPPED`를 추가한다. `Create`는 스캔 사용 여부에 따라 `PENDING` 또는 `SKIPPED`로 시작한다.
  - `Quarantine`을 판정만 기록하는 `MarkScanMalicious`로 바꾸고, `RequestRescan`(`FAILED`→`PENDING`), `SkipScan`(`PENDING`→`SKIPPED`), `ReleaseMalware`를 추가한다. 네 행위 모두 버전과 `updatedAt`을 올린다.
  - `CanDownload`·`CanPreview`·`CanShare`는 스캔 설정 `MalwareScanPolicy`(사용 여부와 대응 단계 `MalwareResponseLevel`: `WARN`·`RESTRICT`·`QUARANTINE`)를 받는다.
- **권한.** `FILES_PREVIEW`는 Mount 범위 권한이며 DB의 비트 15(값 32768)에 저장한다. `FILES_READ`가 없으면 `FILES_DOWNLOAD`·`FILES_WRITE`와 함께 뺀다. 소유자·활성 `ADMIN`과 기본 `MEMBER`·`VIEWER` Role에 적용한다. MCP 미리보기는 원문을 전송하므로 `files:read` scope를 요구한다. [Space와 Mount 권한](../security/permissions.md)
- **DTO.** 커밋된 `FileScanDto`에서 `UpdatedAt`을 빼고, `FileAccessStatus`에 `WARNING`·`RESTRICTED`를 더한다. 이를 기대하는 기존 테스트도 함께 고친다.
- **AI 요약 제거(반영함).** LLM 기반 AI 요약을 v1에서 빼면서 `FileDto.AiMetadata`, `FileAiMetadataDto`, `FileAnnotationSnapshot.AiMetadata`와 `FileAiMetadataReadSnapshot`을 지웠다. 상세 응답에 `aiMetadata`가 없다. 태그는 Magika 파일 유형의 자동 태그로 붙인다. [자동 태그 적용](tag-use-cases.md#자동-태그-적용-tg-08)
- **오류 코드.** `FILE_NAME_CONFLICT`, 입력 검증용 `FILE_CHANGES_REQUIRED`·`FILE_EXPECTED_VERSION_INVALID`, 다운로드용 내부 코드 `FILE_STORAGE_MISSING`, 악성 대응용 `FILE_MALWARE_RESTRICTED`를 추가한다. File 유즈케이스는 `CONTENT_NAME_CONFLICT`를 `FILE_NAME_CONFLICT`로 바꾼다. HTTP 카탈로그에는 `FILE_NAME_CONFLICT`·`FILE_INVALID_STATUS`·`FILE_QUARANTINED`·`FILE_MALWARE_RESTRICTED`를 409로 등록하고, 아직 없는 Folder 오류 코드와 `MOUNT_ARCHIVED`도 함께 등록한다. [오류 카탈로그](../../src/CloudSharp.Api/Contracts/Mapping/ErrorHttpStatusCodeCatalog.cs)
- **공용 지원.** `FolderUseCaseSupport`의 범위 재확인과 조상 확인을 Files와 함께 쓰도록 콘텐츠 공용 지원으로 옮긴다. 조상 확인은 오류 코드를 직접 고르지 않고 결과만 반환한다. 그래야 대상 쪽은 `FILE_INVALID_STATUS`, 목적지 쪽은 `FOLDER_INVALID_STATUS`를 쓸 수 있다.
- **목록 계약.** `FileEntryDto.PreviewStatus`는 `FilePreviewStatus` enum이다. 목록·검색 유즈케이스에서 파일 항목의 `accessStatus`·`previewStatus`·`tags`를 채우는 변경은 [Content 유즈케이스](content-use-cases.md#선행-변경)에서 다룬다.
- **위치(`ancestors`).** Core의 FL-01·FL-02 응답에 `ancestors`를 더했다. 조상 사슬 포트와 DTO 변경, 남은 저장소 작업은 [Folder 유즈케이스의 선행 변경](folder-use-cases.md#선행-변경)에서 함께 다룬다.
- **스키마.** `files`의 EF 엔티티를 `directory_entries`·`folders`와 함께 만든다. `file_scan_status_t`에 `SKIPPED`를 추가한다. `access_status`와 관련 CHECK·인덱스 대신 `malware_released_at`(`scan_status='MALICIOUS'`일 때만 값이 있음)을 둔다. `latest_*_analysis_id` 외래 키는 `file_analyses`를 만들 때 연결한다.
- **설계 문서.** 이 문서와 [바이러스 스캔 정책](../decisions/virus-scan-policy.md)에 맞춰 `.llm`의 다음 문서를 고쳤다. File·FileAnalysis·AuditEvent·DownloadGrant·ShareLink·Mount 도메인, 콘텐츠 테이블과 ENUM·권한 비트, 콘텐츠·전송 API(`scan.updatedAt` 제거, `accessStatus` 값, 미리보기 권한), 휴지통·태그 API와 공유 API의 경로, 관리자 API, 공통 계약과 인가 문서, [권한 계약](../../contracts/permissions/README.md)이다. 권한 계약의 콘텐츠 표는 `M` 경로와 Mount 유효 권한으로 바꿨다. 이어서 Space Role 도메인의 기본 `MEMBER`·`VIEWER` 권한에 `FilesPreview`를 더하고, MCP scope 표에서 미리보기를 `files:read`로 옮겼다. `docs/security/permissions.md`는 `FILES_PREVIEW`를 구현할 때 갱신한다.

## 검증 기준

- **상세.** `PURGING`·`PURGED` 파일의 404와 `TRASHED` 파일의 200을 확인한다. 다른 Mount의 파일과 파일 자리에 넣은 폴더 PublicId는 404다. checksum의 hex→base64url 변환과 null 처리, 버전으로 만든 ETag도 확인한다. `accessStatus`가 대응 단계와 해제 여부로 계산되는지, 해제된 탐지 파일이 `MALICIOUS`·`AVAILABLE`로 보이는지 확인한다. `ancestors`가 최상위부터 부모까지의 순서인지, 최상위 파일은 빈 배열인지, FL-02로 옮긴 뒤에는 새 위치의 사슬인지 확인한다.
- **projection.** 휴지통 파일과 `RESTRICT`·`QUARANTINE` 단계의 미해제 탐지 파일은 `BLOCKED`이고 `thumbnailAvailable`이 false다. `WARN` 단계에서는 탐지 파일도 정상 표시한다. 분석 전 파일의 `PENDING`, 태그의 정렬, 상세와 목록의 계산 결과 일치를 확인한다.
- **변경.** 이름과 부모를 함께 바꿔도 버전은 1만 오른다. 대소문자만 바꾸는 이름 변경은 성공한다. 파일·폴더 교차 이름 충돌, `TRASHING`·`RESTORING` 항목의 이름 점유와 `TRASHED` 항목의 이름 해제, 만료 전 예약과의 충돌을 검증한다.
  - 다른 Mount의 폴더나 파일 PublicId를 부모로 지정하면 404다. `TRASHING` 조상 아래의 대상 파일은 `FILE_INVALID_STATUS`, `TRASHING` 목적지는 `FOLDER_INVALID_STATUS`다.
  - 탐지 파일의 변경 성공, storage key와 `mimeType` 불변, 변경 없는 요청의 저장 생략과 같은 ETag 반환도 확인한다.
- **동시성.** 오래된 `If-Match`와 검사 판정 기록 이전의 ETag는 412다. 서로 다른 파일을 같은 위치에 같은 이름으로 동시에 옮기면 하나만 성공한다. 목적지 폴더의 휴지통 요청이나 Mount 보관과 경합한 이동은 한쪽으로 직렬화되며, 휴지통 트리 아래에 `ACTIVE` 파일이 남지 않는다.
- **접근 판정.** 세 단계와 네 용도의 모든 조합과 해제된 파일의 허용을 확인한다. `WARN`·`RESTRICT` 단계의 다운로드는 사용자 확인 없이 경고와 함께 허용된다. 스캔이 꺼져 있으면 탐지 파일도 제한하지 않는다. `PENDING`·`PASSED`·`FAILED`·`SKIPPED`는 허용하고, `TRASHING`·`TRASHED`·`RESTORING` 파일과 그런 조상 아래 파일은 `FILE_INVALID_STATUS`, `PURGING`·`PURGED`는 404다. 보관된 Space·Mount에서도 판정한다. grant를 발급한 뒤 탐지, 단계 상향, 휴지통 요청이 생기면 다음 Range 요청부터 거부하는지 확인한다. 단계를 바꾸면 캐시 TTL이 지난 뒤 이미 탐지된 파일의 판정과 표시에도 새 단계가 적용되는지 확인한다.
- **검사와 재검사.** 판정이 `PENDING`에서만 기록되는지, 탐지가 Outbox와 같은 트랜잭션에 기록되는지 검증한다. 휴지통 상태 파일에도 기록되어 복원 뒤에도 판정이 유지되는지, `PURGED` 파일은 바꾸지 않는지, 버전 충돌 시 롤백 후 재처리되는지도 확인한다. 재검사는 `FAILED`에서만 `PENDING`으로 되돌리며, 재검사 중에는 접근을 허용한다.
- **스캔 끄기.** 스캔이 꺼져 있으면 새 파일은 `SKIPPED`로 생기고 `MALWARE_SCAN`을 계획하지 않는다. 스캔을 끄면 그 전에 계획된 대기·진행 중 검사가 취소되어 파일이 `SKIPPED`가 되고, 늦게 끝난 검사는 파일을 바꾸지 않는다. 꺼져 있는 동안 탐지 파일은 제한하지 않으며, 다시 켜면 제한이 돌아오고 새 파일만 검사한다.
- **관리자.** `SYSTEM_ADMIN`이 아닌 요청은 거부한다. 해제의 사유 필수·`If-Match`·감사 기록, `MALICIOUS`가 아닌 파일의 409, 이미 해제된 파일의 200을 확인한다. 삭제 중이거나 삭제된 Space의 파일은 FL-06 목록에 없지만 상세는 열리고, FL-07로 해제되는지 확인한다.
- **권한.** `FILES_PREVIEW`가 없으면 미리보기는 404이고, 썸네일은 `FILES_READ`만으로 허용된다. `FILES_READ`를 거부하면 `FILES_PREVIEW`도 무효다. [기존 File 도메인 테스트](../../tests/CloudSharp.Core.Tests/Domain/Files/FileTests.cs)
