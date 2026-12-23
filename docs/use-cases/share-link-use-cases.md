# Share Link 유즈케이스

CloudSharp Production v1에서 파일이나 폴더 하나를 Space 밖의 사용자에게 공유하는 ShareLink 유즈케이스를 다룬다. Mount 안에서 공유 링크를 관리하는 쪽(목록·생성·상세·정책 변경·비활성화·다시 활성화·폐기), 공유 token을 가진 방문자가 쓰는 공개 접근(검증·폴더 탐색·다운로드 grant 발급), 그리고 공유 grant 스트림의 재검사와 다운로드 집계, 만료 처리, 대상 영구 삭제에 따른 폐기, 끝난 링크의 정리가 대상이다. 원문 바이트를 보내는 스트림과 사용자 grant는 Download 유즈케이스가, 공유 대상을 휴지통에 넣고 지우는 처리는 [Trash 유즈케이스](trash-use-cases.md)가 맡으며, 이 문서는 그 경계에서 공유 쪽 규칙만 정한다. [ShareLink 도메인 설계](../../.llm/domains/share-link.md) · [공유·공개 API 설계](../../.llm/api/sharing-public.md) · [전송·공유 테이블](../../.llm/database/transfer-sharing.md#share_links) · [다운로드 파이프라인](../../.llm/pipeline/download.md) · [DownloadGrant 도메인](../../.llm/domains/download-grant.md) · [권한 계약](../../contracts/permissions/README.md#휴지통태그공유-endpoint) · [공유 token 종류](../../src/CloudSharp.Core/Common/Tokens/TokenKind.cs)

공유 링크 생성(SH-02), 공개 grant 발급(SH-10), 공유 grant 스트림 검사(SH-11)는 [원문 접근 정책(FL-03)](file-use-cases.md#접근-판정-fl-03)을 `SHARE` 용도로 호출한다. 공유 링크의 유효성, 파일 식별자와 소속, 공유 root 범위는 공유 쪽에서 확인한다.

다른 문서가 공유 설계로 넘긴 결정도 여기서 정했다. 링크가 허용하는 다운로드·미리보기에 만든 사람의 권한을 요구할지와 `WARN` 단계에서 방문자에게 경고하는 방식([File](file-use-cases.md#생성휴지통전송과의-경계)), 영구 삭제로 폐기한 링크 행의 정리 시점([Trash](trash-use-cases.md#영구-삭제-항목-정리-tr-09)), 공유 테이블의 Mount 연결([콘텐츠 테이블](../../.llm/database/content.md#관계-생성삭제-순서)), 공개 탐색의 위치 표시([Content](content-use-cases.md#다른-유즈케이스와의-경계))다.

`.llm` 설계에 없거나 설계와 다르게 정한 동작은 [공유 기본값](#공유-기본값)에 고르지 않은 대안과 함께 모았고, 본문에서는 해당 규칙 뒤에 "(기본값 N)"을 붙였다. 표시가 없는 규칙은 `.llm` 설계나 기존 유즈케이스 문서의 결정을 옮긴 것이다. 기본값은 모두 확정했고 `.llm` 설계, 권한 계약과 File·Trash·Content 유즈케이스에 반영했다. 관련 변경은 [선행 변경](#선행-변경)에 있다.

## 공통 규칙

- **경로.** `S`는 `/api/v2/spaces/{spacePublicId}`, `M`은 `S/mounts/{mountPublicId}`, `L`은 `M/share-links/{shareLinkPublicId}`, `P`는 `/public/v2/shares/{shareToken}`이다.
- **행위자.** 관리 유즈케이스(SH-01~07)의 행위자는 활성 계정의 Session 사용자다. MCP는 공유 링크 관리 API를 쓸 수 없다. 공개 유즈케이스(SH-08~10)는 로그인 없이 공유 token과, 설정된 경우 비밀번호로만 접근한다. token은 사용자나 MCP principal을 만들지 않는다. 내부 유즈케이스(SH-11~14)의 행위자는 시스템이다.
- **관리 인가.** `MountAuthorizationFilter`가 공유 대상이 속한 Mount의 유효 `FILES_READ`를 확인하고, [Tag 유즈케이스의 선행 변경](tag-use-cases.md#선행-변경)에서 정한 Space 범위 요구 권한으로 조회에는 `SHARES_VIEW`, 변경에는 `SHARES_MANAGE`를 함께 확인한다. Space 권한은 Mount 요구 권한 다음에 `AuthorizedMountContext.Space`의 유효 권한으로 보며, Mount 덮어쓰기의 영향을 받지 않는다. 권한 계약이 공유 경로를 "리소스 404"로 정했으므로 둘 중 하나라도 없으면 미존재와 같은 404다(`maskPermissionDenied: true`). `FILES_WRITE`는 요구하지 않는다.
- **허용 상태.** 조회는 Space와 Mount가 `ACTIVE`·`ARCHIVED`일 때, 변경은 둘 다 `ACTIVE`일 때 허용한다. 보관 상태에서도 비활성화와 폐기는 허용하고 공개 접근도 계속된다(기본값 4).
- **권한 상한(기본값 1).** 링크를 만들거나(SH-02) 바꾸거나(SH-04) 다시 켜는(SH-06) 요청자는 결과 정책이 허용하는 접근을 그 Mount에서 직접 할 수 있어야 한다. 결과 정책이 다운로드를 허용하면 Mount 유효 `FILES_DOWNLOAD`, 미리보기를 허용하면 `FILES_PREVIEW`가 필요하며, 없으면 403 `PERMISSION_DENIED`다. 요청자는 이미 링크와 대상을 볼 수 있으므로 숨길 정보가 없고, 바뀌는 권한을 요청자가 가져야 하는 [Mount 덮어쓰기 변경](../api/mount-api.md#mt-08과-mt-09-권한-덮어쓰기-교체)과 같은 응답이다. 비활성화와 폐기는 노출을 줄이므로 확인하지 않는다.
- **링크의 소유(기본값 2).** 링크는 만든 사람 개인이 아니라 Space의 리소스다. 요청자의 권한은 위의 세 시점에만 보고 공개 접근 때 다시 평가하지 않는다. 그래서 생성자가 정지·탈퇴·제거되거나 그 Mount의 권한을 잃어도, Mount의 공개 범위나 덮어쓰기가 바뀌어도 링크는 그대로 동작한다. `SHARES_VIEW`를 가진 멤버가 목록에서 생성자(`createdBy`)와 함께 확인하고, `SHARES_MANAGE`를 가진 멤버가 생성자와 관계없이 바꾸거나 폐기한다.
- **SYSTEM_ADMIN.** 구현된 다른 관리 API처럼 `SYSTEM_ADMIN`도 실제 OWNER·Membership으로 평가하고 전역 우회를 쓰지 않는다. 우회는 영속 감사 경로를 연결할 때 켠다. [관리자 우회 감사](../decisions/api-admin-bypass-audit.md)
- **소속.** 링크 PublicId와 공유 대상 PublicId는 경로의 Mount 안에서만 해석한다. 다른 Mount·Space의 링크와 대상은 미존재와 같은 404다. 콘텐츠는 다른 Mount로 옮길 수 없으므로 링크의 Mount는 바뀌지 않으며, 링크는 Mount 내부 ID를 함께 저장한다(기본값 3).
- **대상.** 파일 하나 또는 폴더 하나다. 폴더 링크는 그 아래 트리 전체를 공유하며, 공개 접근 때마다 항목이 공유 root 아래에 있는지 확인한다. 그래서 공유 폴더 안으로 옮겨 온 항목은 그때부터 보이고, 밖으로 옮긴 항목은 그때부터 보이지 않는다. 공유 폴더 자체를 같은 Mount 안에서 옮기거나 이름을 바꿔도 링크는 그대로 동작한다. Mount 최상위 전체는 공유할 수 없다. 같은 대상에 정책이 다른 링크를 여러 개 만들 수 있다.
- **token.** `ITokenIssuer.Issue(TokenKind.ShareLink)`로 `cs_share_` 접두사와 32바이트를 인코딩한 43자 base64url 본문을 만들고 HMAC-SHA-256 해시만 저장한다. 원문과 공유 URL은 생성 응답에서 한 번만 반환하며 목록·상세·로그·감사·멱등 기록에 남기지 않는다. 잃어버린 token은 다시 볼 수 없으므로 새 링크를 만들고 기존 링크를 폐기한다.
- **응답 header와 로그.** 공유 API의 모든 응답은 `Cache-Control: no-store`를 쓰고, 공개 응답에는 `Referrer-Policy: no-referrer`를 더한다. 접근 로그와 trace는 token 구간을 `[REDACTED]`로 바꾸고 route template만 남기며, token을 query string이나 redirect `Location`에 옮기지 않는다. 공개 요청은 링크를 찾은 뒤 로그에 token 대신 링크 PublicId를 남긴다. [Capability token 경로 보호](../../.llm/api/common-contract.md#11-capability-token-경로-보호) · [Invite API의 같은 규칙](../api/space-invite-api.md#공통-계약)

### 상태

```mermaid
stateDiagram-v2
    [*] --> ACTIVE: SH-02 생성
    ACTIVE --> DISABLED: SH-05 비활성화
    DISABLED --> ACTIVE: SH-06 다시 활성화
    ACTIVE --> REVOKED: SH-07 폐기, SH-13 대상 영구 삭제
    DISABLED --> REVOKED: SH-07 폐기, SH-13 대상 영구 삭제
    ACTIVE --> EXPIRED: SH-12 만료 시각 경과
    DISABLED --> EXPIRED: SH-12 만료 시각 경과
```

- **유효 상태(기본값 5).** 저장 상태가 `ACTIVE`·`DISABLED`여도 `expiresAt`이 지났으면 모든 판정과 응답에서 `EXPIRED`로 본다. SH-12가 저장 상태를 바꾸기 전에도 만료 시각부터 공개 접근이 막히고, 관리 응답의 `status`도 `EXPIRED`다. `REVOKED`와 `EXPIRED`는 끝난 상태이며 되돌릴 수 없다.

| 유효 상태 | 공개 접근 | 관리 목록 기본 표시 | 정책 변경(SH-04) | 비활성화(SH-05) | 다시 활성화(SH-06) | 폐기(SH-07) |
|---|---|---|---|---|---|---|
| `ACTIVE` | 아래 조건을 만족하면 허용 | 표시 | 허용 | `DISABLED`로 | 저장하지 않고 200 (기본값 7) | `REVOKED`로, 204 |
| `DISABLED` | 404 `SHARE_NOT_FOUND` | 표시 | 허용 | 저장하지 않고 200 (기본값 7) | `ACTIVE`로 | `REVOKED`로, 204 |
| `EXPIRED` | 404 `SHARE_NOT_FOUND` | `status` 조건으로만 | 409 `SHARE_EXPIRED` | 409 `SHARE_EXPIRED` | 409 `SHARE_EXPIRED` | 저장하지 않고 204 (기본값 7) |
| `REVOKED` | 404 `SHARE_NOT_FOUND` | `status` 조건으로만 | 409 `SHARE_REVOKED` | 409 `SHARE_REVOKED` | 409 `SHARE_REVOKED` | 저장하지 않고 204 (기본값 7) |

- **공개 접근 조건.** 공개 접근(SH-08~11)은 다음을 모두 만족해야 한다.
  1. 링크의 유효 상태가 `ACTIVE`다.
  2. Space가 `ACTIVE`·`ARCHIVED`이고, Mount는 보관 상태여도 된다(기본값 4). `DELETING`·`DELETED` Space의 링크는 동작하지 않는다.
  3. 비밀번호가 있는 링크는 요청의 비밀번호가 맞다. 이 확인은 대상 상태보다 먼저 한다(기본값 10).
  4. 공유 대상과 그 조상 폴더가 모두 `ACTIVE`다. 대상이 휴지통에 들어가면 링크는 남아 있지만 동작하지 않고, 복원하면 다시 동작한다. 영구 삭제하면 SH-13이 폐기한다.
  5. 내보내는 파일이 접근 판정 FL-03을 용도 `SHARE`로 통과한다. 스캔이 켜져 있으면 `RESTRICT`·`QUARANTINE` 단계의 미해제 탐지 파일은 거부되고, `WARN` 단계에서는 경고와 함께 허용된다. [대응 단계 표](file-use-cases.md#악성-코드-대응)
- **다운로드 한도(기본값 6).** `maxDownloadCount`는 완료된 다운로드 수의 상한이다. 한도에 이르러도 링크 상태는 바뀌지 않으며, 새 다운로드 grant 발급과 새 다운로드 스트림 시작만 막힌다. 검증·탐색과 미리보기는 계속되고, 미리보기 스트림은 세지 않는다. 관리자는 SH-04로 한도를 올리거나 없애 다시 허용할 수 있다. 한도를 엄격하게 지키려면 미리보기도 끈다.

## 유즈케이스 목록

| ID    | 유즈케이스                   | 사용 주체  | API                                                                | 행위자·조건                                                                         | 성공 결과                                                           |
| ----- | ----------------------- | ------ | ------------------------------------------------------------------ | ------------------------------------------------------------------------------ | --------------------------------------------------------------- |
| SH-01 | 공유 링크 목록 조회             | API    | `GET M/share-links`                                                | Mount `FILES_READ`와 Space `SHARES_VIEW`                                        | 200, `items`, `nextCursor`                                      |
| SH-02 | 공유 링크 생성                | API    | `POST M/share-links`                                               | `FILES_READ`와 `SHARES_MANAGE`, 활성 Space·Mount, 권한 상한(기본값 1), `Idempotency-Key` | 201, 링크, 한 번만 주는 `shareToken`·`shareUrl`, `ETag`, `Location: L` |
| SH-03 | 공유 링크 상세 조회             | API    | `GET L`                                                            | `FILES_READ`와 `SHARES_VIEW`                                                    | 200, 링크와 ETag                                                   |
| SH-04 | 공유 정책 변경                | API    | `PATCH L`                                                          | `FILES_READ`와 `SHARES_MANAGE`, 활성 Space·Mount, 권한 상한, 링크 `If-Match`            | 200, 링크와 ETag                                                   |
| SH-05 | 공유 링크 비활성화              | API    | `POST L/disable`                                                   | `FILES_READ`와 `SHARES_MANAGE`, 보관 상태에서도 허용(기본값 4), 링크 `If-Match`               | 200, 링크와 ETag                                                   |
| SH-06 | 공유 링크 다시 활성화            | API    | `POST L/activate`                                                  | `FILES_READ`와 `SHARES_MANAGE`, 활성 Space·Mount, 권한 상한, 링크 `If-Match`            | 200, 링크와 ETag                                                   |
| SH-07 | 공유 링크 폐기                | API    | `DELETE L`                                                         | `FILES_READ`와 `SHARES_MANAGE`, 보관 상태에서도 허용(기본값 4), 링크 `If-Match`               | 204와 ETag                                                       |
| SH-08 | 공개 검증                   | API    | `POST P/verify`                                                    | 유효한 token, 비밀번호                                                                | 200, 공개 링크 정보                                                   |
| SH-09 | 공개 탐색                   | API    | `POST P/browse`                                                    | 유효한 token, 비밀번호, 폴더 링크                                                         | 200, `folder`, `ancestors`, `items`, `nextCursor`               |
| SH-10 | 공개 다운로드 grant 발급        | API    | `POST P/download-grants`                                           | 유효한 token, 비밀번호, 링크 정책                                                         | 201, `downloadUrl`, `expiresAt`                                 |
| SH-11 | 공유 grant 스트림 검사·집계 (내부) | API    | 없음. `GET /public/v2/downloads/{downloadToken}`의 Download 유즈케이스가 호출 | subject가 `SHARE_LINK`인 grant                                                   | 스트림 허용 여부, 시도·완료 수                                              |
| SH-12 | 만료 처리 (내부)              | Worker | 없음. 주기 Worker                                                      | 시스템                                                                            | 만료 시각이 지난 링크의 `EXPIRED` 전이                                      |
| SH-13 | 대상 영구 삭제에 따른 폐기 (내부)    | Worker | 없음. TR-06의 PURGE batch가 호출                                         | 시스템                                                                            | 대상 링크의 `REVOKED` 전이                                             |
| SH-14 | 끝난 링크 정리 (내부)           | Worker | 없음. 주기 cleanup job과 TR-09                                          | 시스템                                                                            | 링크 행 hard delete                                                |

구현은 기획서 로드맵의 share link(P2-07, P0)에 맞추며, 선행 작업인 download grant·stream(P2-06)과 Folder·File metadata(P2-02) 뒤에 진행한다. [공유 링크 저장소](../events/share-link-events.md#저장-경로)가 업무 변경과 Outbox 이벤트를 같은 트랜잭션에서 저장한다. TR-06에서 SH-13의 대상별 폐기까지 연결했다. 감사 저장과 TR-09의 영구 삭제 대상 링크 정리는 별도 작업이다.

## 관리 응답

SH-01 항목, SH-02~06 응답과 SH-03 상세는 같은 형식이다.

```json
{
  "shareLinkPublicId": "01977b66-f9db-7a5e-a8a4-b4615a8e7001",
  "title": "외부 검토용",
  "target": {
    "type": "FOLDER",
    "publicId": "01977b60-8c7e-7d93-b94a-c1f96a0c1001",
    "name": "Documents",
    "lifecycleStatus": "ACTIVE"
  },
  "status": "ACTIVE",
  "passwordProtected": true,
  "allowPreview": true,
  "allowDownload": true,
  "expiresAt": "2026-06-29T12:00:00Z",
  "maxDownloadCount": 50,
  "completedDownloadCount": 3,
  "createdBy": {
    "userPublicId": "01977b57-1b2c-7d3e-8f40-5a6b7c8d9001",
    "displayName": "Mina"
  },
  "lastAccessedAt": "2026-06-23T08:10:00Z",
  "createdAt": "2026-06-22T12:00:00Z",
  "updatedAt": "2026-06-22T12:00:00Z"
}
```

- API 설계 예시의 필드에 `title`, `target.lifecycleStatus`, `createdBy`(기본값 8)와 `lastAccessedAt`(기본값 13)을 더했다. token과 `shareUrl`, 비밀번호와 그 해시, 내부 ID, 다운로드 시도 수는 담지 않는다. 시도 수는 로그와 지표로 본다.
- `status`는 [유효 상태](#상태)다. `target`은 조회 시점의 대상 이름과 상태이므로, 대상이 휴지통에 있으면 링크가 왜 동작하지 않는지 화면에서 알 수 있다.
- ETag는 링크 버전으로 만든다. 버전은 정책과 상태가 바뀔 때만 오르며, 다운로드 수와 접근 시각은 버전을 바꾸지 않는다(기본값 6·13). 그래서 방문자가 내려받는 동안에도 관리자의 ETag가 유지된다.

## 목록 (SH-01)

- **query(기본값 8).** `status`(반복 가능, `ACTIVE`·`DISABLED`·`EXPIRED`·`REVOKED`, 기본 `ACTIVE`와 `DISABLED`), `targetPublicId`(그 파일·폴더를 대상으로 한 링크만), `createdBy`(`ANY`·`ME`, 기본 `ANY`), `direction`(`ASC`·`DESC`, 기본 `DESC`), `limit`, `cursor`다. 정렬은 생성 시각 하나이며, 같으면 PublicId에 같은 방향을 적용한다. 기본 순서가 최근 링크 순이므로 데모의 최근 링크 API를 대신한다.
- **유효 상태 조건.** `status`는 유효 상태로 판정한다. 저장소는 `ACTIVE`·`DISABLED` 조건에 만료 시각이 없거나 지나지 않은 행을, `EXPIRED` 조건에 저장 상태가 `EXPIRED`이거나 만료 시각이 지난 `ACTIVE`·`DISABLED` 행을 담는다.
- **대상 조건.** `targetPublicId`가 경로 Mount의 항목이 아니면 404가 아니라 빈 페이지다. 다른 조건과 같이 결과만 거른다.
- **페이지.** `limit`은 기본 50, 1~100이며 [공통 cursor 계약](../../.llm/api/common-contract.md#7-cursor-pagination)을 따른다. 저장 계층이 생성 시각과 PublicId로 위치 토큰을 만들고, API가 요청자·route와 `cursor`·`limit`을 뺀 조건에 묶어 서명한다. 다른 조건에 쓰면 400 `CURSOR_INVALID`이고, 페이지마다 필터가 최신 권한을 다시 평가한다.
- 조회에는 트랜잭션과 잠금을 쓰지 않는다. 링크, 대상의 이름·상태, 생성자를 한 번의 조회로 읽는다.

## 생성 (SH-02)

```json
{
  "target": {
    "type": "FILE",
    "publicId": "01977b61-48fa-799f-bd8f-d39f4f7a2001"
  },
  "title": "계약서 검토용",
  "expiresAt": "2026-06-29T12:00:00Z",
  "password": "optional-example",
  "allowPreview": true,
  "allowDownload": true,
  "maxDownloadCount": 5
}
```

1. **입력.** `target`(`type`은 `FILE`·`FOLDER`, `publicId`)은 필수다. `title`은 선택이며 trim 후 1~255자다(기본값 8). `expiresAt`은 선택이며 생략·null은 만료 없음, 값은 현재보다 뒤여야 한다. `password`는 선택이며 [비밀번호 규칙](#공유-기본값)을 따른다(기본값 15). `allowPreview`·`allowDownload`는 생략하면 true다. `maxDownloadCount`는 선택이며 생략·null은 무제한, 값은 1 이상이다. 다운로드를 허용하지 않는 링크에도 둘 수 있으며 그때는 효과가 없다. `Idempotency-Key`가 필요하다. 형식 검사는 트랜잭션 전에 한다.
2. **권한 상한(기본값 1).** 트랜잭션 전에 `AuthorizedMountContext`의 유효 권한으로 확인한다. 다운로드를 허용하면 `FILES_DOWNLOAD`, 미리보기를 허용하면 `FILES_PREVIEW`가 필요하며, 없으면 403이다. 대상을 읽기 전이므로 대상의 존재는 드러나지 않는다.
3. **해시와 token.** 비밀번호를 `IPasswordHasher`로 해시하고 token을 발급한다. 둘 다 트랜잭션 밖에서 한다. 비밀번호 해시는 CPU 비용이 커서 그동안 잠금을 잡지 않기 위해서다.
4. **잠금과 범위.** 트랜잭션 첫 단계에서 Mount 행을 공유 잠금(`FOR SHARE`)으로 잠그고, Mount와 Space가 `ACTIVE`인지 다시 확인한다(`ContentUseCaseSupport.ConfirmActiveScopeAsync`). 보관 상태이면 409 `MOUNT_ARCHIVED`·`SPACE_ARCHIVED`다. Mount 보관, 그리고 배타 잠금을 쓰는 폴더 이동·폴더 휴지통 요청과 직렬화된다.
5. **대상.** 파일은 `IFileAccessReader`로, 폴더는 `IFolderReader`와 `IFolderAncestryReader`로 경로 Mount 안에서 읽는다.
   - 없거나, 다른 Mount·Space에 속하거나, `target.type`과 종류가 다르거나, `PURGING`·`PURGED`이면 404다.
   - 대상이나 조상이 `ACTIVE`가 아니면 파일은 409 `FILE_INVALID_STATUS`, 폴더는 409 `FOLDER_INVALID_STATUS`다.
   - 파일 대상은 FL-03을 용도 `SHARE`로 판정하므로, `RESTRICT`·`QUARANTINE` 단계의 미해제 탐지 파일이면 409 `FILE_MALWARE_RESTRICTED`·`FILE_QUARANTINED`다. 요청자는 대상을 볼 수 있으므로 이 409들은 숨기지 않는다. 폴더 대상은 그 아래 파일의 판정을 보지 않으며, 공개 접근 때 파일마다 판정한다.
6. **생성.** `ShareLink.Create`에 Space·Mount·대상의 내부 ID, 요청자, token 해시, 비밀번호 해시, 정책, `IClock.UtcNow`를 넘겨 `ACTIVE`, 버전 1, 다운로드 수 0인 링크를 만들어 등록한다. 멱등 완료 기록(재생할 수 없는 secret 응답과 링크 PublicId)과 함께 커밋한다. `ShareLinkCreated` Outbox 이벤트와 감사 기록은 각각 구현한 뒤 같은 트랜잭션에 넣는다.
7. **응답.** 201과 [관리 응답](#관리-응답)에 `shareToken`과 `shareUrl`을 더해 반환한다. `shareUrl`은 웹 공유 화면의 상대 경로 `/share/{shareToken}`이다(기본값 8). `ETag: "v1"`, `Location: L`이다.

- **멱등.** `Idempotency-Key`는 요청자·POST·`M/share-links` 경로에 묶는다. 지문은 미디어 타입, `target`·`title`·`expiresAt`·`allowPreview`·`allowDownload`·`maxDownloadCount`, 그리고 비밀번호 원문이 아니라 비밀번호 유무로 만든다(기본값 15). Mount 필터가 멱등 필터보다 먼저 실행되므로 재시도에도 최신 권한이 필요하다.
  - 생성 응답은 token을 담으므로 재생하지 않는다. 완료된 요청을 같은 키로 다시 보내면 409 `SECRET_RESPONSE_NOT_REPLAYABLE`과 `shareLinkPublicId`를 반환한다. 응답을 잃은 클라이언트는 그 링크를 폐기하고 새 키로 다시 만든다.
  - 다른 입력은 409 `IDEMPOTENCY_KEY_REUSED`, 처리 중인 같은 요청은 409 `IDEMPOTENCY_REQUEST_IN_PROGRESS`다. [멱등 키 구현](../../src/CloudSharp.Api/README.md#idempotency-key)

## 상세 (SH-03)

- 경로 Mount의 링크를 상태와 관계없이 [관리 응답](#관리-응답) 형식과 ETag로 반환한다. 끝난 링크도 보존 기간 동안 조회할 수 있다. 다른 Mount·Space의 링크 PublicId는 404다.
- 조회에는 트랜잭션과 잠금을 쓰지 않는다. 응답의 버전과 링크 필드는 같은 snapshot에서 나온다.

## 정책 변경 (SH-04)

```json
{
  "expiresAt": null,
  "removePassword": true,
  "maxDownloadCount": 100
}
```

1. **입력.** `title`, `expiresAt`, `password`, `removePassword`, `allowPreview`, `allowDownload`, `maxDownloadCount` 중 하나 이상이 필요하다. 생략한 필드는 그대로 둔다. `title`·`expiresAt`·`maxDownloadCount`의 null은 각각 제목 없음·만료 없음·무제한이며, API는 생략과 null을 구분해 바인딩한다.
   - `password`는 새 비밀번호로 바꾸며 null은 400이다. 비밀번호를 없애려면 `removePassword: true`를 보낸다. `password`와 `removePassword: true`를 함께 보내면 400이다.
   - `expiresAt`은 현재보다 뒤여야 한다. 링크 `If-Match`가 필요하다.
2. **해시.** 새 비밀번호는 트랜잭션 밖에서 해시한다.
3. **잠금과 범위.** SH-02와 같다. 보관 상태이면 409다.
4. **처리 순서.** 링크 조회(404) → `If-Match` 대조(412) → 유효 상태 확인(409 `SHARE_REVOKED`·`SHARE_EXPIRED`) → 한도 확인(409) → 권한 상한(403) → 도메인 행위 → 저장 순서로 처리한다.
   - **한도(기본값 6).** 새 `maxDownloadCount`가 현재 완료 수보다 작으면 409 `SHARE_DOWNLOAD_LIMIT_TOO_SMALL`이다. 같으면 허용하며, 그 뒤로 새 다운로드가 막힌다.
   - **권한 상한(기본값 1).** 상태와 관계없이 바꾼 뒤의 정책으로 확인한다. 다운로드를 허용하는 링크라면 만료 시각이나 제목만 바꾸는 요청도 `FILES_DOWNLOAD`가 필요하다. 권한이 없는 관리자는 SH-05·07로 노출을 줄일 수 있다.
5. **저장과 응답.** `ShareLink.UpdatePolicy`는 실제로 바뀐 경우에만 버전과 `updatedAt`을 한 번 올린다. 새 비밀번호는 같은 문자열이어도 바뀐 것으로 본다. 바뀐 것이 없으면 저장하지 않고 현재 ETag와 200을 반환한다. 관찰한 버전을 낙관적 동시성 원본 값으로 저장하며, 다운로드 수와 접근 시각 열은 덮어쓰지 않는다. 저장할 때 완료 수가 새 한도를 넘었다는 CHECK 위반도 409 `SHARE_DOWNLOAD_LIMIT_TOO_SMALL`로 바꾼다. `ShareLinkUpdated` Outbox와 감사(기본값 16)를 같은 트랜잭션에 기록한다. 응답은 [관리 응답](#관리-응답)과 새 ETag다.

- 버전이 오르면 이미 발급한 공유 grant는 다음 Range 요청부터 거부된다(기본값 12). 비밀번호를 바꾸면 방문자는 새 비밀번호를 다시 입력해야 한다.

## 비활성화·다시 활성화·폐기 (SH-05~07)

세 요청 모두 본문 없이 링크 `If-Match`를 보낸다. 같은 상태로의 전이와 끝난 링크의 폐기는 [상태 표](#상태)를 따른다(기본값 7).

- **비활성화(SH-05).** `ACTIVE`를 `DISABLED`로 바꾸고 `disabledAt`을 기록한다. 끝난 링크는 409다. 보관된 Space·Mount에서도 허용하므로(기본값 4) Mount를 잠그지 않고 링크 버전으로만 경합을 막는다. 응답은 200과 [관리 응답](#관리-응답), ETag다. `ShareLinkDisabled` Outbox와 감사(기본값 16)를 기록한다.
- **다시 활성화(SH-06).** `DISABLED`를 `ACTIVE`로 바꾸고 `disabledAt`을 지운다. 끝난 링크는 409다. 노출을 다시 만들므로 SH-04와 같이 Mount 공유 잠금으로 활성 범위를 확인하고(보관 상태 409), 권한 상한을 확인한다(기본값 1). 대상 상태는 보지 않는다. 대상이 휴지통에 있으면 활성화해도 복원 전까지 공개 접근은 404다. `ShareLinkActivated` Outbox와 감사를 기록한다.
- **폐기(SH-07).** `ACTIVE`·`DISABLED`를 `REVOKED`로 바꾸고 `revokedAt`을 기록한다. 이미 `REVOKED`·`EXPIRED`이면 버전과 관계없이 저장하지 않고 204를 반환하며, `If-Match` 헤더는 그래도 필요하다(기본값 7). 보관 상태에서도 허용하므로 Mount를 잠그지 않는다(기본값 4). 응답은 204와 ETag이며, 저장하지 않았으면 현재 버전이다. 실제 폐기 시 `ShareLinkRevoked`에 사유 코드 `DIRECT`를 남기고 감사와 함께 저장한다. 폐기는 되돌릴 수 없고, 이미 발급한 grant도 다음 Range 요청부터 거부된다.

## 공개 접근 (SH-08~10)

### 공통 흐름

1. **요청 제한(기본값 14).** 요청의 IP와 token 해시로 공개 공유 요청 제한을 먼저 확인한다. 넘었으면 429 `RATE_LIMITED`와 `Retry-After`다. limiter를 확인할 수 없으면 fail closed로 503이다.
2. **입력.** 본문 형식을 먼저 검사한다(400). token은 형식이 틀려도 400이 아니라 미등록과 같은 404 `SHARE_NOT_FOUND`다.
3. **링크.** token을 해시해 링크, Space·Mount 상태, 공유 대상과 그 조상 사슬의 상태를 한 번에 읽는다(`IShareLinkAccessReader`). 링크가 없거나, 유효 상태가 `ACTIVE`가 아니거나, Space가 `ACTIVE`·`ARCHIVED`가 아니면 404 `SHARE_NOT_FOUND`다.
4. **비밀번호.** 링크에 비밀번호가 있으면 요청의 `password`를 `IPasswordHasher`로 확인한다. 없으면 401 `SHARE_PASSWORD_REQUIRED`, 틀리면 401 `SHARE_PASSWORD_INVALID`다. 비밀번호가 없는 링크에 보낸 `password`는 무시한다. 대상 상태보다 먼저 확인하므로 비밀번호를 모르는 사람은 대상이 휴지통에 있는지 알 수 없다(기본값 10).
5. **공유 대상.** 대상이나 조상이 `ACTIVE`가 아니면 404 `SHARE_NOT_FOUND`다. 파일 링크는 대상 파일을 FL-03(`SHARE`)으로 판정하고, 거부되면 같은 404다.
6. **기록.** 성공한 요청은 접근 시각을 조건부로 갱신한다(기본값 13).

- 공개 유즈케이스는 트랜잭션과 잠금을 쓰지 않는다. 요청마다 링크와 대상을 새로 읽으므로 폐기·비활성화·정책 변경·휴지통 요청은 다음 요청부터 반영된다.
- 공개 경로의 401은 사용자 Session 만료가 아니다. 클라이언트는 `/public/v2`의 401을 로그인 만료로 처리하지 않고 `error.code`로 구분한다. 화면은 먼저 비밀번호 없이 SH-08을 호출하고, `SHARE_PASSWORD_REQUIRED`를 받으면 비밀번호를 묻는다.
- 비밀번호는 저장하지 않으며, 방문자는 SH-08~10을 호출할 때마다 본문에 비밀번호를 보낸다. 입력 타입의 `ToString`은 token과 비밀번호를 가린다.

### 공개 항목 (기본값 9)

검증 응답의 파일과 탐색 응답의 항목은 공개 필드만 담은 파일·폴더 합 타입이다. 폴더 항목은 `entryType: FOLDER`, `publicId`, `name`, `updatedAt`을 담는다. 파일 항목은 다음과 같다.

```json
{
  "entryType": "FILE",
  "publicId": "01977b61-48fa-799f-bd8f-d39f4f7a2001",
  "name": "contract.pdf",
  "sizeBytes": 204800,
  "mimeType": "application/pdf",
  "updatedAt": "2026-06-22T12:01:00Z",
  "downloadAvailable": true,
  "previewAvailable": true,
  "previewKind": "PDF",
  "malwareWarning": false
}
```

- `downloadAvailable`은 링크가 다운로드를 허용하고, 한도에 이르지 않았고, FL-03(`SHARE`)이 허용할 때 true다.
- `previewAvailable`은 링크가 미리보기를 허용하고, FL-03이 허용하고, 미리보기 상태가 `AVAILABLE`일 때 true다. `previewKind`는 그때의 미리보기 종류이며 아니면 null이다. inline으로 열 수 없는 종류는 미리보기 설계를 따른다. [미리보기 상태](file-use-cases.md#목록-항목)
- `malwareWarning`은 스캔이 켜져 있고 `WARN` 단계의 미해제 탐지 파일일 때 true다. 클라이언트는 내려받기 전에 경고를 보여 준다. `RESTRICT`·`QUARANTINE` 단계의 탐지 파일은 목록에 남지만 두 가용 값이 false다. 접근 상태는 현재 스캔 설정으로 계산하므로 저장 계층에서 거를 수 없고, 거르면 페이지가 덜 찬다.
- 내부 ID, 생성자, 제목, Space·Mount, checksum, 태그, 검사·수명 주기 상태, storage 정보, 공유 root보다 위의 위치는 담지 않는다.

### 공개 검증 (SH-08)

본문은 `{"password": "optional-example"}`이며 `password`는 선택이다.

```json
{
  "targetType": "FILE",
  "targetName": "contract.pdf",
  "passwordProtected": true,
  "allowPreview": true,
  "allowDownload": true,
  "expiresAt": "2026-06-29T12:00:00Z",
  "file": {
    "entryType": "FILE",
    "publicId": "01977b61-48fa-799f-bd8f-d39f4f7a2001",
    "name": "contract.pdf",
    "sizeBytes": 204800,
    "mimeType": "application/pdf",
    "updatedAt": "2026-06-22T12:01:00Z",
    "downloadAvailable": true,
    "previewAvailable": true,
    "previewKind": "PDF",
    "malwareWarning": false
  }
}
```

- [공통 흐름](#공통-흐름)을 통과하면 200과 API 설계의 필드를 반환한다. 파일 링크는 탐색할 수 없으므로 `file`에 [공개 파일 항목](#공개-항목-기본값-9)을 더하고, 폴더 링크는 `file: null`이다(기본값 9).
- 다운로드 수와 한도는 보여 주지 않는다. 한도에 이르렀는지는 `downloadAvailable`로 알 수 있다.

### 공개 탐색 (SH-09)

```json
{
  "password": "optional-example",
  "folderPublicId": null,
  "cursor": null,
  "limit": 50,
  "sort": "NAME",
  "direction": "ASC"
}
```

1. **공통.** [공통 흐름](#공통-흐름)을 따른다.
2. **대상 종류.** 파일 링크는 탐색할 수 없으므로 409 `SHARE_INVALID_TARGET`이다. 비밀번호를 확인한 뒤에 판정한다(기본값 10).
3. **위치.** `folderPublicId`가 null이면 공유 root다. 값이 있으면 링크의 Mount에서 폴더를 읽고 조상 사슬을 확인한다. 폴더가 없거나, 파일이거나, 다른 Mount·Space에 속하거나, 사슬에 공유 root가 없거나, 폴더나 사슬의 폴더가 `ACTIVE`가 아니면 404 `SHARE_ITEM_NOT_FOUND`다(기본값 10). 범위 밖에 있는 폴더와 없는 폴더를 구분하지 않는다.
4. **조건.** `type`·`sort`·`direction`·`limit`·`cursor`의 값, 기본값과 폴더 그룹 정렬은 [목록 CT-01·02](content-use-cases.md#목록-ct-0102)와 같다(기본값 9). 다만 조건을 query가 아니라 본문으로 받는다.
5. **항목.** 그 위치의 `ACTIVE` 항목만 담고, 처리 중인 `TRASHING`·`RESTORING` 항목은 숨긴다(기본값 9). 파일 항목의 가용 값은 파일이 있는 페이지에서 스캔 설정과 분석 결과를 한 번씩 읽어 계산한다(`IMalwareScanPolicyReader`·`IFileAnnotationReader`).
6. **위치 표시(기본값 9).** `folder`는 지금 위치의 `publicId`·`name`이며 root에서는 공유 폴더 자신이다. `ancestors`는 공유 root부터 지금 위치의 부모까지이며 root에서는 빈 배열이다. 공유 root보다 위의 폴더는 담지 않는다.
7. **cursor.** 공통 cursor 계약대로 route 값(공유 token)과, `cursor`·`limit`을 뺀 조건(`folderPublicId`·`type`·`sort`·`direction`)에 묶어 서명한다. 요청자는 익명이다. 다른 링크·폴더·조건에 쓰면 400 `CURSOR_INVALID`다. 페이지마다 링크와 대상을 다시 확인한다.

### 공개 다운로드 grant 발급 (SH-10)

```json
{
  "password": "optional-example",
  "filePublicId": "01977b61-48fa-799f-bd8f-d39f4f7a2001",
  "purpose": "DOWNLOAD"
}
```

1. **입력.** `filePublicId`는 필수다. `purpose`는 API 설계가 후속으로 미룬 미리보기 grant의 구분 값이며 `DOWNLOAD`·`PREVIEW` 중 하나다. 생략하면 `DOWNLOAD`다(기본값 9). `Idempotency-Key`는 받지 않는다(기본값 11).
2. **공통.** [공통 흐름](#공통-흐름)을 따른다.
3. **정책.** `DOWNLOAD`인데 링크가 다운로드를 허용하지 않으면 403 `SHARE_DOWNLOAD_DISABLED`, 완료 수가 한도에 이르렀으면 403 `SHARE_LIMIT_EXCEEDED`다(기본값 6). `PREVIEW`인데 미리보기를 허용하지 않으면 403 `SHARE_PREVIEW_DISABLED`다. 링크 정책을 항목보다 먼저 보므로 파일의 존재와 관계없이 같은 결과다.
4. **파일.** 파일 링크는 `filePublicId`가 대상과 같아야 하며, 다르면 404 `SHARE_ITEM_NOT_FOUND`다. 폴더 링크는 링크의 Mount에서 FL-03(`SHARE`)으로 파일을 판정하고, FL-03이 돌려준 조상 목록에 공유 root가 있는지 확인한다. 파일이 없거나, 다른 Mount에 속하거나, root 밖에 있거나, FL-03이 거부하면 404 `SHARE_ITEM_NOT_FOUND`다(기본값 10).
5. **미리보기.** `PREVIEW`는 파일의 미리보기 상태가 `AVAILABLE`이고 inline으로 열 수 있는 종류일 때만 발급한다. 분석을 기다리는 파일을 포함해 그 밖에는 409 `PREVIEW_UNSUPPORTED`다(기본값 9).
6. **저장소.** 저장소 객체가 있는지 확인한다. 없으면 경고 로그와 지표를 남기고, 파일 링크는 404 `SHARE_NOT_FOUND`, 폴더 링크는 404 `SHARE_ITEM_NOT_FOUND`다.
7. **발급.** Redis에 subject `SHARE_LINK`, 링크 내부 ID, 파일 내부 ID·PublicId, 용도, 정책 버전을 담은 grant를 저장한다. 정책 버전은 발급할 때의 링크 버전이다(기본값 12). TTL과 token 형식은 Download 설계(기본 5분, `cs_dl_`)를 따르며, Redis 장애는 fail closed로 503이다.
8. **응답.** 201과 `downloadUrl`, `expiresAt`, `malwareWarning`이다. `downloadUrl`은 사용자 grant와 같은 스트림 경로(`/public/v2/downloads/{downloadToken}`)다.

```json
{
  "downloadUrl": "/public/v2/downloads/cs_dl_once_only",
  "expiresAt": "2026-06-22T12:05:00Z",
  "malwareWarning": false
}
```

- 발급은 다운로드 수를 바꾸지 않는다. 시도·완료 수는 스트림(SH-11)이 센다.
- 폴더 링크의 파일은 하나씩 grant를 받는다. 폴더 묶음 다운로드는 두지 않는다.

## 공유 grant 스트림 (SH-11)

Download 유즈케이스의 스트림이 subject가 `SHARE_LINK`인 grant의 Range 요청마다 호출하는 공유 쪽 검사와 집계다. grant 자체의 검증, Range·`If-Range` 처리, 응답 header와 저장소 경로 확인은 Download 설계가 정한다. 실패는 다운로드 계약대로 404다.

Download 스트림은 공통 `IDownloadGrantStore`에서 grant를 조회할 때 쓴 `TokenHash`와 시도 표시 여부를 `ShareGrantStreamContext`에 담아 전달한다. SH-11은 같은 `TokenHash`로 grant 본문에 시도·완료를 표시한다. [Redis 저장소 계약](../repositories/share-link-repositories.md#공유-다운로드-grant-저장소-redis)

1. **재검사(기본값 12).** 링크를 내부 ID로 다시 읽는다(`IShareLinkAccessReader`). 유효 상태가 `ACTIVE`이고, 버전이 grant의 정책 버전과 같고, Space가 `ACTIVE`·`ARCHIVED`여야 한다. 그다음 FL-03(`SHARE`)과 공유 root 범위(폴더 링크) 또는 대상 일치(파일 링크)를 다시 확인한다. 그래서 정책 변경·비활성화·폐기·만료, 대상의 휴지통 이동, root 밖으로의 이동, 탐지와 대응 단계 상향이 다음 Range 요청부터 반영된다.
2. **시작(기본값 6).** `DOWNLOAD` grant에 시도 표시가 아직 없으면 첫 스트림 요청으로 본다. 이때 한도가 있고 완료 수가 한도에 이르렀으면 404로 거부한다. 통과하면 grant 기록에 시도 표시를 원자적으로 남기고, 표시를 처음 남긴 요청만 `download_attempt_count`를 1 올린다. 이미 시작한 grant의 이어받기는 한도 때문에 끊지 않는다. 그 사이 만료된 grant에는 시도·완료 표시를 남기지 않는다([저장소 기본값 6](../repositories/share-link-repositories.md#저장소-기본값)).
3. **완료(기본값 6).** 파일의 마지막 바이트를 담은 응답을 끝까지 보낸 뒤 grant 기록에 완료 표시를 원자적으로 남기고, 처음 남긴 경우에만 완료 수를 조건부로 1 올린다. 조건은 완료 수가 시도 수보다 작고, 한도가 있으면 한도보다 작은 것이다. 조건 때문에 올리지 못하면 로그와 지표만 남긴다.
4. **오류 격리.** 집계가 실패해도 전송을 실패시키지 않는다. 집계는 링크 버전을 올리지 않는다.

- `PREVIEW` grant는 세지 않는다.
- 한 grant는 시도와 완료를 한 번씩만 센다. 그래서 TTL 안의 재요청과 이어받기가 수를 부풀리지 않는다. 병렬 Range로 마지막 구간이 먼저 끝나면 전체를 받기 전에 완료로 셀 수 있다.
- 한도 직전에 시작한 스트림 여러 개가 함께 끝나면 한도를 넘는 전송이 생길 수 있다. 완료 수는 한도에서 멈추고 DB CHECK(`completed <= max`, `completed <= attempt`)를 어기지 않는다.

## 만료 처리 (SH-12)

- 주기 Worker가 저장 상태가 `ACTIVE`·`DISABLED`이고 만료 시각이 지난 링크를 만료 시각·내부 ID 순서로 batch로 읽는다. `(status, expires_at)` 인덱스를 쓴다.
- 링크마다 `Expire(now)`로 `EXPIRED`로 바꾸고 버전과 `updatedAt`을 올린 뒤, 관찰한 버전으로 저장하고 `ShareLinkExpired`를 Outbox에 기록한다. 같은 때의 폐기 등으로 버전이 충돌하면 건너뛰고 다음 실행에서 다시 본다.
- 공개 접근과 관리 응답은 이 Worker를 기다리지 않고 유효 상태로 판정한다(기본값 5). Worker는 저장 상태를 맞춰 목록 조건, 보존 정리, 이벤트에 쓴다. 만료의 상태 시각은 `expiresAt`이며 따로 열을 두지 않는다.
- Space·Mount 상태와 관계없이 처리하며 감사 기록은 남기지 않는다(기본값 16).

## 대상 영구 삭제에 따른 폐기 (SH-13)

- TR-06의 PURGE가 파일·폴더를 `PURGED`로 확정하는 batch 트랜잭션에서 `IShareLinkRevoker`(RP-92)를 호출한다. 그 항목을 대상으로 하는 유효한 `ACTIVE`·`DISABLED` 링크를 `Revoke`로 폐기하고 실제 전이마다 `ShareLinkRevoked`에 사유 코드 `TARGET_PURGED`를 남긴다. 이미 끝난 링크는 그대로 둔다. [Trash PURGE](trash-use-cases.md#purge)
- RP-92 구현이 실제 폐기한 링크마다 같은 트랜잭션에 시스템 행위자의 감사를 한 건 등록한다(기본값 16). TR-06은 반환된 `Result`를 확인하고 저장한다. 실패하면 폐기와 이벤트, 감사가 함께 롤백된다. [저장소 기본값 7](../repositories/share-link-repositories.md#저장소-기본값)
- 폴더 PURGE는 하위 항목을 batch마다 `PURGED`로 확정하므로, 하위 항목을 대상으로 한 링크도 그 batch에서 폐기된다.
- PURGE 요청으로 대상이 `PURGING`이 된 때부터 공개 접근은 이미 404다. 이 단계는 링크 상태를 정리해 관리 화면과 보존 정리에 맞춘다.
- 휴지통 이동(TR-02)과 복원(TR-03)은 링크를 바꾸지 않는다. 사용자 변경과 버전이 충돌하면 TR-06의 batch 재처리 규칙을 따른다.

## 끝난 링크 정리 (SH-14)

- 주기 cleanup job이 `REVOKED` 링크는 `revokedAt`, `EXPIRED` 링크는 `expiresAt`에서 90일이 지나면 hard delete한다. `.llm`의 보존 정책이다.
- 영구 삭제된 항목을 참조하는 링크는 90일을 기다리지 않는다. TR-09가 `PURGED` 메타데이터를 지우는 같은 실행에서, 그보다 먼저 그 항목을 참조하는 링크 행을 지운다(기본값 17). `share_links`가 파일·폴더 행을 RESTRICT로 참조하기 때문이다. 링크의 생성·폐기 이력은 AuditEvent에 남는다.
- 지운 링크의 token은 미등록과 같은 404다. 정리 대상이 아닌 링크가 남아 있는 동안 생성자 User 행은 hard delete되지 않는다. [User 관계와 삭제](../../.llm/database/identity.md#관계와-삭제)

## 동시성

- **관리 변경끼리.** SH-04~07은 링크 버전(`If-Match`)과 관찰한 버전 저장으로 경합을 막는다. 같은 링크의 동시 변경은 하나만 성공하고 나머지는 412다. 끝난 링크의 폐기만 버전을 보지 않는다(기본값 7).
- **보관과 변경.** SH-02·04·06은 Mount 공유 잠금으로 Mount 보관과 직렬화되므로, 보관 뒤에 커밋되는 생성·변경·활성화가 없다. SH-05·07은 보관 상태에서도 허용하므로 잠그지 않는다(기본값 4).
- **생성과 휴지통.** SH-02의 Mount 공유 잠금은 폴더 휴지통 요청의 배타 잠금과 직렬화된다. 파일 휴지통 요청은 공유 잠금이라 함께 들어갈 수 있으며, 그때는 휴지통으로 가는 파일에 링크가 생길 수 있다. 그런 링크는 공개 접근에서 404이고, 복원하면 동작하며, 영구 삭제하면 SH-13이 폐기하고 SH-14가 지운다.
- **다운로드 수와 관리.** 다운로드 수와 접근 시각은 버전 밖에서 원자적인 조건부 SQL로 올린다(기본값 6·13). 그래서 다운로드가 진행되어도 관리자의 ETag가 바뀌지 않으며, SH-04 저장은 이 열들을 덮어쓰지 않는다. 한도를 낮추는 변경과 완료 집계가 겹치면 행 잠금으로 직렬화되고, 뒤에 실행된 쪽이 DB 조건과 CHECK를 최신 값으로 판정한다. 한도 변경이 지면 409, 집계가 지면 로그만 남는다.
- **공개 접근과 변경.** 공개 유즈케이스는 잠그지 않고 요청마다 새로 읽는다. 변경이 커밋되기 직전에 시작한 요청은 이전 상태로 응답할 수 있지만, 그 요청이 발급한 grant는 버전이 달라 다음 Range 요청부터 거부된다(기본값 12).
- **만료 Worker와 변경.** 만료 시각이 지난 링크는 유효 상태가 `EXPIRED`이므로 SH-04·06이 409로 끝난다. Worker와 폐기가 겹치면 Worker가 버전 충돌로 건너뛴다.
- **영구 삭제와 변경.** SH-13과 사용자 변경이 겹치면 한쪽이 버전 충돌을 받는다. TR-06의 batch는 다시 읽어 처리하고, 사용자는 412를 받은 뒤 상세에서 폐기된 링크를 본다.

## 오류 계약

관리 유즈케이스(SH-01~07):

| 상황 | API 결과 |
|---|---|
| 잘못된 UUID·필드, 알 수 없는 필드, 허용하지 않는 `target.type`·`status`·`createdBy`·`direction`, 범위 밖 `limit`·`maxDownloadCount`, 제목·비밀번호 규칙 위반, 지난 `expiresAt`, 빈 PATCH, `password: null`, `password`와 `removePassword: true`를 함께 보냄, 잘못된 `If-Match` 형식, 없거나 잘못된 `Idempotency-Key` | 400 `REQUEST_VALIDATION_FAILED` |
| 위조됐거나 조건과 맞지 않는 cursor | 400 `CURSOR_INVALID` |
| Session 인증 실패, MCP credential | 401 공통 인증 오류 |
| 결과 정책이 요구하는 `FILES_DOWNLOAD`·`FILES_PREVIEW`가 없음 (기본값 1) | 403 `PERMISSION_DENIED` |
| Space·Mount·링크·대상 미존재, 다른 Mount·Space의 링크·대상, `target.type`과 종류가 다른 대상, `PURGING`·`PURGED` 대상, `MOUNT_VIEW`·`FILES_READ`·`SHARES_VIEW`·`SHARES_MANAGE` 부족, `DELETING`·`DELETED` Space | 404 `RESOURCE_NOT_FOUND` |
| 대상 파일이나 그 조상이 `ACTIVE`가 아님 | 409 `FILE_INVALID_STATUS` |
| 대상 폴더나 그 조상이 `ACTIVE`가 아님 | 409 `FOLDER_INVALID_STATUS` |
| 파일 대상이 `RESTRICT`·`QUARANTINE` 단계의 미해제 탐지 파일 | 409 `FILE_MALWARE_RESTRICTED`·`FILE_QUARANTINED` |
| 폐기된 링크의 정책 변경·비활성화·다시 활성화 | 409 `SHARE_REVOKED` |
| 만료된 링크(시각만 지난 링크 포함)의 정책 변경·비활성화·다시 활성화 | 409 `SHARE_EXPIRED` |
| 한도를 현재 완료 수보다 낮춤 (기본값 6) | 409 `SHARE_DOWNLOAD_LIMIT_TOO_SMALL` |
| 보관된 Space·Mount에 생성·정책 변경·다시 활성화 | 409 `SPACE_ARCHIVED`·`MOUNT_ARCHIVED` |
| 멱등 키를 다른 입력에 재사용, 같은 요청이 처리 중, 완료된 생성의 재시도 | 409 `IDEMPOTENCY_KEY_REUSED`·`IDEMPOTENCY_REQUEST_IN_PROGRESS`·`SECRET_RESPONSE_NOT_REPLAYABLE` |
| 링크 ETag 불일치 또는 저장 시 버전 충돌 | 412 `PRECONDITION_FAILED` |
| SH-04~07의 `If-Match` 누락 | 428 `PRECONDITION_REQUIRED` |
| PostgreSQL 가용성 장애 | 503 `DEPENDENCY_UNAVAILABLE` |

관리 경로의 미존재와 권한 부족은 code까지 같은 404 `RESOURCE_NOT_FOUND`이므로 `SHARE_NOT_FOUND`는 공개 경로에만 쓴다. 필터의 확인 순서와 Space 권한의 확인 위치는 [Tag 오류 계약](tag-use-cases.md#오류-계약)과 같고, 도메인 불변 조건 위반은 409 `REQUEST_CONFLICT`로 바꾼다.

공개 유즈케이스(SH-08~10):

| 상황 | API 결과 |
|---|---|
| 본문 형식 오류, 허용하지 않는 `purpose`·`type`·`sort`·`direction`, 범위 밖 `limit`, 128자를 넘거나 공백만 된 비밀번호 | 400 `REQUEST_VALIDATION_FAILED` |
| 위조됐거나 다른 링크·폴더·조건의 cursor | 400 `CURSOR_INVALID` |
| 비밀번호가 필요한데 보내지 않음 | 401 `SHARE_PASSWORD_REQUIRED` |
| 비밀번호가 틀림 | 401 `SHARE_PASSWORD_INVALID` |
| 다운로드 비허용, 미리보기 비허용, 완료 수가 한도에 이름 | 403 `SHARE_DOWNLOAD_DISABLED`·`SHARE_PREVIEW_DISABLED`·`SHARE_LIMIT_EXCEEDED` |
| token 형식 오류·미등록, `DISABLED`·`REVOKED`·`EXPIRED` 링크, `DELETING`·`DELETED` Space, 사용할 수 없는 공유 대상(대상이나 조상이 `ACTIVE`가 아님, 파일 링크의 공유 차단 탐지 파일, 파일 링크의 저장소 객체 없음) | 404 `SHARE_NOT_FOUND` |
| 링크 안에서 찾을 수 없는 항목: 없거나 다른 Mount의 항목, 공유 root 밖의 항목, `ACTIVE`가 아닌 항목, 폴더 링크의 공유 차단 탐지 파일, 폴더 링크의 저장소 객체 없음, 파일 링크에서 대상과 다른 `filePublicId` (기본값 10) | 404 `SHARE_ITEM_NOT_FOUND` |
| 파일 링크 탐색 | 409 `SHARE_INVALID_TARGET` |
| 미리보기를 줄 수 없는 파일의 `PREVIEW` grant | 409 `PREVIEW_UNSUPPORTED` |
| 요청 제한 초과 (기본값 14) | 429 `RATE_LIMITED` |
| PostgreSQL·Redis·요청 제한 저장소 장애 | 503 `DEPENDENCY_UNAVAILABLE` |

두 404는 각각 원인과 관계없이 status·code·message·details가 같다. 스트림(SH-11)의 실패는 Download 계약대로 404다.

## 다른 유즈케이스와의 경계

- **File·Folder.** 생성과 공개 접근은 FL-03(`SHARE`)과 조상 확인을 그대로 쓴다. 공유 링크는 파일·폴더의 버전과 응답을 바꾸지 않는다. 파일·폴더 응답에 공유 여부를 표시할지는 [추가로 정할 항목](#추가로-정할-항목)에 있다. [접근 판정](file-use-cases.md#접근-판정-fl-03)
- **Trash.** TR-02·03은 링크를 바꾸지 않는다. TR-06 PURGE가 SH-13을 부르고, TR-09는 메타데이터를 지우기 전에 영구 삭제 대상 링크 행을 먼저 지운다(기본값 17). [Trash 경계](trash-use-cases.md#다른-유즈케이스와의-경계)
- **Content.** SH-09는 CT-01·02의 위치 목록과 정렬·cursor 계약이 같고 `ACTIVE` 항목만 읽는 별도 포트 `IActiveContentChildrenReader`를 쓴다(기본값 9). 위치 표시는 공유 root 아래만 담는다. [Content 경계](content-use-cases.md#다른-유즈케이스와의-경계)
- **Download.** 사용자 grant 발급, 스트림의 Range·header·저장소 경로 확인, grant의 저장 형식은 Download 유즈케이스가 맡는다. 이 문서는 subject가 `SHARE_LINK`인 grant의 발급(SH-10)과 스트림의 공유 쪽 검사·집계(SH-11)만 정한다. 공유 grant는 용도·정책 버전·집계 표시를 담는다(기본값 6·12). [DownloadGrant 도메인](../../.llm/domains/download-grant.md)
- **Space.** Space를 보관해도 링크는 동작한다(기본값 4). `DELETING`이 되면 공개·관리 모두 404이며, 링크 행은 Space 삭제 완료 흐름이 콘텐츠 행보다 먼저 지운다. [Space 삭제 완료](../decisions/follow-up-use-cases.md#유즈케이스)
- **Mount.** Mount 보관은 생성·정책 변경·다시 활성화만 막는다(기본값 4). 공개 범위(`PRIVATE`)와 권한 덮어쓰기의 변경은 기존 링크에 영향을 주지 않는다(기본값 2).
- **Membership·User.** 생성자의 정지·탈퇴·제거는 링크에 영향을 주지 않는다(기본값 2). 생성자 User 행은 링크가 남아 있는 동안 hard delete되지 않는다.
- **이벤트와 감사.** Outbox 이벤트는 `ShareLinkCreated`·`ShareLinkUpdated`·`ShareLinkDisabled`·`ShareLinkActivated`·`ShareLinkRevoked`·`ShareLinkExpired`다. [공통 적재 설계](../adr/outbox-worker.md#공유-링크-폐기-예시)에 따라 ShareLink가 실제 변경을 기록하고 저장소가 이벤트를 수집한다. 무변경·멱등 성공 시 이벤트는 없다. `ShareLinkAccessed`는 v1에서 남기지 않는다(기본값 13). 감사 범위는 기본값 16이다. token, 비밀번호와 그 해시는 이벤트·감사·로그에 남기지 않는다. [AuditEvent 기준](../../.llm/auth/security-testing.md#5-auditevent-기준)
- **알림·MCP·관리자.** 링크 접근 알림, MCP 연결, Space 구분 없는 관리자 링크 목록은 v1에 두지 않는다.

## v1에 두지 않는 것

- 여러 대상을 묶은 공유와 업로드를 받는 공유 링크. `.llm` 설계에서 뺐다.
- token 다시 보기와 재발급. 잃으면 새 링크를 만들고 기존 링크를 폐기한다.
- 공개 썸네일과 폴더 묶음(ZIP) 다운로드.
- Mount 최상위 전체 공유.
- 링크별 IP 제한, 방문자 이메일 확인, 접근 알림.

## Core 구현 계약

| 유즈케이스                                    | 입력                                                                                                                                                                           | 결과                                                                   |
| ---------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | -------------------------------------------------------------------- |
| `ListShareLinksUseCase` (SH-01)          | `ListShareLinksQuery(Mount, Cursor, Limit, Statuses, TargetPublicId?, CreatedByMe, Descending)`                                                                              | `ShareLinkPageDto(Items, NextCursor)`                                |
| `CreateShareLinkUseCase` (SH-02)         | `CreateShareLinkCommand(Mount, Target, Title?, ExpiresAt?, Password?, AllowPreview, AllowDownload, MaxDownloadCount?)`                                                       | `CreateShareLinkResultDto(ShareLink, ShareToken, ShareUrl, Version)` |
| `GetShareLinkUseCase` (SH-03)            | `GetShareLinkQuery(Mount, ShareLinkPublicId)`                                                                                                                                | `ShareLinkResultDto(ShareLink, Version)`                             |
| `UpdateShareLinkUseCase` (SH-04)         | `UpdateShareLinkCommand(Mount, ShareLinkPublicId, ExpectedVersion, TitleChange?, ExpiresAtChange?, PasswordChange?, AllowPreview?, AllowDownload?, MaxDownloadCountChange?)` | `ShareLinkResultDto`                                                 |
| `DisableShareLinkUseCase` (SH-05)        | `DisableShareLinkCommand(Mount, ShareLinkPublicId, ExpectedVersion)`                                                                                                         | `ShareLinkResultDto`                                                 |
| `ActivateShareLinkUseCase` (SH-06)       | `ActivateShareLinkCommand(Mount, ShareLinkPublicId, ExpectedVersion)`                                                                                                        | `ShareLinkResultDto`                                                 |
| `RevokeShareLinkUseCase` (SH-07)         | `RevokeShareLinkCommand(Mount, ShareLinkPublicId, ExpectedVersion)`                                                                                                          | `RevokeShareLinkResultDto(Version)`                                  |
| `VerifyShareLinkUseCase` (SH-08)         | `VerifyShareLinkQuery(ShareToken, Password?)`                                                                                                                                | `PublicShareDto`                                                     |
| `BrowseShareLinkUseCase` (SH-09)         | `BrowseShareLinkQuery(ShareToken, Password?, FolderPublicId?, Cursor, Limit, Type, Sort, Descending)`                                                                        | `PublicShareFolderPageDto(Folder, Ancestors, Items, NextCursor)`     |
| `IssueShareDownloadGrantUseCase` (SH-10) | `IssueShareDownloadGrantCommand(ShareToken, Password?, FilePublicId, Purpose)`                                                                                               | `ShareDownloadGrantDto(DownloadToken, ExpiresAt, MalwareWarning)`    |
| `ExpireShareLinksUseCase` (SH-12)        | `ExpireShareLinksCommand(BatchSize)`                                                                                                                                         | 바꾼 링크 수                                                              |
| `CleanupShareLinksUseCase` (SH-14)       | `CleanupShareLinksCommand(BatchSize)`                                                                                                                                        | 지운 링크 수                                                              |

- `Mount`는 `AuthorizedMountContext`다. `Target`은 `TrashTarget`과 같은 형태의 `ShareLinkTarget(Type, PublicId)`이다. `*Change`는 Folder의 변경 값 객체처럼 생략과 null을 구분하며, `PasswordChange`는 새 비밀번호 설정과 제거 중 하나다.
- `ShareLinkDto`는 [관리 응답](#관리-응답)의 필드를, `PublicShareDto`와 `PublicShareEntryDto`(파일·폴더)는 [공개 항목](#공개-항목-기본값-9)의 필드를 담는다. 위치 표시는 공개용 `{publicId, name}` 목록이며 Folder의 `ContentAncestorDto`를 그대로 쓰지 않는다.
- SH-01~10은 `UseCases/Shares` 아래에 두고 `AddShareServices`에서 `AddLoggedUseCase`로 등록한다. SH-12·14는 Worker 호스트의 handler가 부르는 유즈케이스로 두고 API DI에 등록하지 않는다. SH-11은 Download 스트림 유즈케이스가 쓰는 정책(`ShareGrantStreamPolicy`)과 집계 포트로, SH-13은 TR-06이 쓰는 포트로 둔다. `.llm`의 `IShareLinkUseCases` 묶음 대신 유즈케이스별 `IUseCase<TInput, TOutput>` 계약을 따른다.
- 공개 입력과 생성 결과의 `ToString`은 token, 비밀번호, 공유 URL을 가린다.
- **도메인.** `ShareLink`는 `.llm` 설계의 속성에 Mount 내부 ID(기본값 3)와 제목(기본값 8)을 더한다. 다운로드 수와 접근 시각은 읽기 전용 snapshot 값이다(기본값 6·13). 행위는 `Create`·`Reconstitute`, `UpdatePolicy`, `Disable`·`Activate`, `Revoke`·`Expire`, `CanBrowse`·`CanPreview`·`CanDownload`이며, 시각은 `DateTimeOffset now`로 받는다. 유효 상태 계산(기본값 5)을 더하고, `.llm`의 `RecordAttempt`·`RecordCompleted` 대신 집계 포트를 쓴다(기본값 6). `Revoke`는 끝난 링크에서 바꾸지 않고 성공한다(`.llm`의 반복 폐기 멱등). `Disable`·`Activate`는 이미 목표 상태이면 바꾸지 않는다(기본값 7).

포트 이름은 구현할 때 조정할 수 있지만 책임은 다음과 같이 나눈다. 유즈케이스별 호출 순서와 PostgreSQL·Redis 저장소 계약은 [Share Link Repository](../repositories/share-link-repositories.md)에 있다. 쓰기 포트를 트랜잭션 밖에서 호출하면 programmer error로 처리한다.

| 포트 | 책임 |
|---|---|
| `IShareLinkReader` | Mount 내부 ID와 링크 PublicId로 `ShareLink`와 대상 요약(이름·상태), 생성자 요약을 담은 독립 snapshot을 반환한다. 범위 밖이면 null이다. 변경 유즈케이스는 트랜잭션 안에서 같은 포트로 읽는다. |
| `IShareLinkListReader` | Mount의 링크를 유효 상태·대상·생성자 조건과 생성 시각·PublicId 순서로 한 페이지 읽는다. 대상 요약과 생성자를 함께 읽는다. |
| `IShareLinkWriter` | 새 링크를 등록하고 내부 ID를 돌려준다. 정책·상태 변경을 관찰한 버전으로 등록하며 다운로드 수와 접근 시각 열은 쓰지 않는다. 한도 CHECK 위반은 `SHARE_DOWNLOAD_LIMIT_TOO_SMALL`로 바꾼다. |
| `IShareLinkAccessReader` | token 해시나 링크 내부 ID로 링크, Space·Mount 상태, 공유 대상(종류·이름·상태, 파일이면 공개 파일 필드)과 조상 사슬의 상태를 한 번의 조회로 읽는다. 공개 요청과 스트림의 Range 요청마다 호출되기 때문이다. |
| `IShareLinkDownloadCounter` | 시도 수 증가, 조건부 완료 수 증가, 접근 시각의 조건부 갱신을 버전 밖에서 한다(기본값 6·13). 트랜잭션을 요구하지 않는다. 링크가 이미 정리되어 없으면 오류로 보지 않는다([저장소 기본값 3](../repositories/share-link-repositories.md#저장소-기본값)). |
| `IShareLinkRevoker` | 현재 트랜잭션에서 지정 항목의 유효한 `ACTIVE`·`DISABLED` 링크에 대해 폐기와 감사를 함께 등록하고 `Result`를 반환한다(SH-13). |
| `IShareLinkMaintenanceReader` | 만료 시각이 지난 `ACTIVE`·`DISABLED` 링크를 batch로 읽는다(SH-12). |
| `IShareLinkCleaner` | 보존 기간이 지난 끝난 링크를 batch로 지운다(SH-14). TR-09에는 `purgedAt`이 기준 시각 이전인 `PURGED` 항목을 참조하는 링크를 집합 단위로 지우는 메서드를 따로 두며, TR-09가 같은 기준 시각으로 메타데이터 정리보다 먼저 호출한다. |
| `IDownloadGrantStore` | 사용자와 공유 링크의 grant를 함께 관리한다. SH-10은 subject `SHARE_LINK`, 용도, 정책 버전을 저장하고 SH-11은 `TokenHash`로 시도·완료를 표시한다(기본값 6·12). |

`ITokenIssuer`·`ITokenHasher`, `IPasswordHasher`, `ContentUseCaseSupport.ConfirmActiveScopeAsync`(`IContentTreeLock`·`ISpaceAuthorizationReader`), 생성 응답의 `createdBy`를 채우는 `IUserRepository`, `IFileReader`, `IFolderReader`, `IFolderAncestryReader`, `IFileAccessReader`·`IMalwareScanPolicyReader`, `FileSourceAccessPolicy`(FL-03), `IFileAnnotationReader`·`FilePreviewPolicy`, 저장소 존재 확인 포트와 공통 `IUnitOfWork`, `ITransactionExecutor`, `IClock`을 재사용한다. 공개 탐색의 목록은 CT-01·02와 정렬·cursor 계약이 같고 `ACTIVE` 항목만 읽는 `IActiveContentChildrenReader`로 읽으며, 저장소 계약은 [Content Repository](../repositories/content-repositories.md#저장소-계약)의 RP-46이다. [Repository 공통 계약](../repositories/persistence-repositories.md)

## 선행 변경

코드와 스키마에 남은 변경이다.

- **도메인.** [ShareLink 도메인 설계](../../.llm/domains/share-link.md)대로 `ShareLink`, 대상 값 객체(FILE·FOLDER 중 정확히 하나의 항목 내부 ID), `ShareLinkStatus`를 만든다. Mount 내부 ID와 제목(기본값 3·8), 유효 상태 계산(기본값 5), 한도 판정(기본값 6), 같은 상태로의 전이와 끝난 링크 폐기의 멱등(기본값 7)을 넣고, 다운로드 수와 접근 시각은 읽기 전용 snapshot으로만 둔다. 상태 전이표, 대상 불변 조건, 만료, 비밀번호 유무, 한도 판정을 단위 테스트로 고정한다.
- **오류 코드.** `SHARE_NOT_FOUND`·`SHARE_ITEM_NOT_FOUND`(404), `SHARE_PASSWORD_REQUIRED`·`SHARE_PASSWORD_INVALID`(401), `SHARE_DOWNLOAD_DISABLED`·`SHARE_PREVIEW_DISABLED`·`SHARE_LIMIT_EXCEEDED`(403), `SHARE_INVALID_TARGET`·`SHARE_REVOKED`·`SHARE_EXPIRED`·`SHARE_DOWNLOAD_LIMIT_TOO_SMALL`(409)를 추가하고 HTTP 카탈로그에 등록한다. `SHARE_BROWSE_OUT_OF_SCOPE`는 만들지 않는다(기본값 10). 입력 검증용 코드는 400 필드 오류로 나가므로 카탈로그에 등록하지 않는다. [오류 카탈로그](../../src/CloudSharp.Api/Contracts/Mapping/ErrorHttpStatusCodeCatalog.cs)
- **스키마(반영함).** `share_links`의 EF 구성에 Mount·파일·폴더와의 복합 외래 키와 목록 인덱스를 두었다. `target_type_t`는 `trash_operations`와 공유한다. 정책·상태 갱신은 다운로드 수와 접근 시각을 보존한다. 저장 중 한도 CHECK 위반은 `SHARE_DOWNLOAD_LIMIT_TOO_SMALL`로 반환한다(기본값 3·6).
- **인가.** Tag 유즈케이스에서 정한 Mount 필터의 Space 범위 요구 권한을 공유 경로에 쓴다. SH-05·07의 허용 상태에 `ARCHIVED`를 넣고(기본값 4), SH-02·04·06에서 `AuthorizedMountContext`의 유효 권한으로 권한 상한을 확인한다(기본값 1).
- **공개 경로.** `/public/v2/shares/{shareToken}` 그룹에 익명 정책, `no-store`·`no-referrer`, token 구간의 로그 가림을 적용한다. Invite의 capability 보호와 로그 가림을 공유 경로로 넓힌다. 공개 공유 요청 제한은 실패 기준과 성공 기준으로 나눠 만들고 수치는 typed options로 읽는다(기본값 14). [Invite capability 보호](../../src/CloudSharp.Api/Middleware/InviteCapabilityProtectionMiddleware.cs)
- **목록 포트(반영함).** `IContentChildrenReader`에 조건을 더하지 않고, 같은 정렬·cursor 계약으로 `ACTIVE` 항목만 읽는 Core 포트 `IActiveContentChildrenReader`를 따로 두었다(기본값 9). PostgreSQL 구현(RP-46)을 scoped로 등록했다. SH-09 완료에는 ShareLink 접근·기록 저장소와 공개 endpoint 연결이 남아 있다. [Content Repository](../repositories/content-repositories.md#저장소-계약)
- **Download.** P2-06에서 현재 `IShareDownloadGrantStore`를 공통 `IDownloadGrantStore`로 통합하고 `ShareGrantStreamContext`와 두 표시 메서드에 `TokenHash`를 전달한다. Redis 구현, `IShareLinkDownloadCounter` 구현과 스트림 연결도 함께 진행한다(기본값 6·12).
- **Trash 연결.** TR-06의 PURGE batch에 `IShareLinkRevoker`(SH-13)를 연결했다. TR-09가 쓰는 `IShareLinkCleaner.DeleteForPurgedContentAsync`는 구현했다. 끝난 링크 정리(SH-14)의 `DeleteEndedAsync`를 구현한 뒤 포트를 DI에 등록한다(기본값 17).
- **설계 문서(반영함).** 이 문서의 결정을 다음 문서에 반영했다.
  - `.llm` 공유: [ShareLink 도메인](../../.llm/domains/share-link.md)(Mount·제목, 유효 상태, 한도의 의미와 집계, 권한 상한, 생성자와의 관계, 오류 코드), [공유·공개 API](../../.llm/api/sharing-public.md)(관리 응답과 목록 조건, 보관 상태 예외, 공개 항목, `purpose`, 오류 코드, 멱등 키, 요청 제한), [전송·공유 테이블](../../.llm/database/transfer-sharing.md#share_links)(`mount_id`와 복합 외래 키, 인덱스, 정리 순서).
  - `.llm` 전송·데이터: [DownloadGrant 도메인](../../.llm/domains/download-grant.md)과 [다운로드 파이프라인](../../.llm/pipeline/download.md)(용도, 정책 버전, 집계 시점), [공통 계약](../../.llm/api/common-contract.md#9-idempotency-key)(공개 grant의 멱등 키, 보관 상태 예외), [콘텐츠 테이블](../../.llm/database/content.md#관계-생성삭제-순서)(Mount 연결과 삭제 순서), [데이터베이스 개요](../../.llm/database/README.md)(관계와 보존 표), [계약 검증](../../.llm/api/validation.md)(공유 검증 항목).
  - 기획서·인가·보안: [기획서](../../.llm/%EB%B0%B1%EC%97%94%EB%93%9C%20%ED%94%84%EB%A1%9C%EB%8D%95%EC%85%98%20%EC%8B%A0%EA%B7%9C%20%EA%B5%AC%EC%B6%95%20%EA%B8%B0%ED%9A%8D%EC%84%9C.md#72-space-권한)(보관 상태 예외, 공개 공유 요청 제한), [인가 설계](../../.llm/auth/authorization.md#51-본인-탈퇴와-작업-요청자-조건)(보관 상태 예외, 권한 상한), [보안 기준](../../.llm/auth/security-testing.md)(요청 제한과 감사), [AuditEvent 도메인](../../.llm/domains/audit-event.md)(감사 범위), 개발 체크리스트 2.6.
  - 계약과 유즈케이스: [권한 계약](../../contracts/permissions/README.md#휴지통태그공유-endpoint)(보관 상태 예외, 권한 상한), [File](file-use-cases.md#생성휴지통전송과의-경계)(공유 경계, 해결한 추가로 정할 항목), [Trash](trash-use-cases.md#영구-삭제-항목-정리-tr-09)(PURGE의 링크 폐기와 정리 순서, 해결한 추가로 정할 항목), [Content](content-use-cases.md#다른-유즈케이스와의-경계)(공개 탐색 경계), [후속 유즈케이스](../decisions/follow-up-use-cases.md#후속이-아닌-항목).

## 공유 기본값

`.llm` 설계와 기존 유즈케이스 문서가 정하지 않았거나, 정한 내용과 다르게 정한 공유 동작이다. 모두 확정했다.

| #   | 항목                   | 결정                                                                                                                                                                                                                                                                                                                                                                           | 고르지 않은 대안                                                                                                                                                                                                               |
| --- | -------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| 1   | 링크가 허용하는 접근과 요청자의 권한 | 생성·정책 변경·다시 활성화의 결과 정책이 다운로드를 허용하면 요청자에게 Mount 유효 `FILES_DOWNLOAD`, 미리보기를 허용하면 `FILES_PREVIEW`를 요구하고, 없으면 403 `PERMISSION_DENIED`다. 비활성화와 폐기는 확인하지 않는다. 다운로드를 거부한 Mount에서 `SHARES_MANAGE`만으로 공개 링크를 만들어 원문을 빼내는 경로를 막는다. Mount 덮어쓰기 변경의 "바뀌는 권한 보유"와 같은 403이다.                                                                                                               | (a) 요구하지 않는다(`.llm` 그대로). `SHARES_MANAGE`가 Mount 덮어쓰기를 우회하는 경로가 된다. (b) 켜지는 값만 확인한다(Mount 덮어쓰기 방식). 다운로드를 허용하는 남의 링크의 만료를 늘리거나 비밀번호를 지우는 일은 권한 없이 할 수 있다.                                                               |
| 2   | 링크의 소유와 생성자 변화       | 링크는 Space의 리소스다. 요청자 권한은 생성·정책 변경·다시 활성화 때만 보고, 생성자의 정지·탈퇴·제거·권한 축소나 Mount 공개 범위·덮어쓰기 변경과 관계없이 동작한다. 관리 응답에 `createdBy`를 담고 목록에 `createdBy=ME` 조건을 둔다. 내부 협업은 Membership, 외부 전달은 링크로 나누고 소유를 Space 중심으로 두는 기획서 원칙과 같다.                                                                                                                                                       | (a) 공개 접근마다 생성자의 현재 Mount 권한을 평가한다. 익명 요청마다 Space·Membership·Role·덮어쓰기를 계산해야 하고, 생성자가 떠나면 링크가 관리자 모르게 멈춘다. (b) 생성자가 `LEFT`가 되면 그 사람의 링크를 자동 폐기한다. Membership 유즈케이스에 공유 정리가 붙고, 팀이 함께 쓰던 링크가 사람 단위로 끊긴다.                 |
| 3   | 공유 테이블의 Mount 연결     | `share_links.mount_id`(NOT NULL)를 두고 `(mount_id, space_id) → mounts(id, space_id)`, `(file_id, mount_id) → files(id, mount_id)`, `(folder_id, mount_id) → folders(id, mount_id)` 복합 외래 키로 일치를 보장한다. 목록 인덱스는 `(mount_id, status, created_at DESC, id DESC)`로 바꾼다. 콘텐츠는 다른 Mount로 옮길 수 없어 값이 바뀌지 않으며, `uploads`와 같은 방식이다.                                                      | 열 없이 대상 항목을 join해 Mount로 거른다. 정렬과 Mount 조건을 한 인덱스로 처리할 수 없어 링크가 많은 Space에서 목록이 느려지고, DB가 Mount 일치를 보장하지 않는다.                                                                                                            |
| 4   | 보관 상태                | 보관된 Space·Mount에서도 공개 접근을 허용한다. 보관은 읽기 전용이며 FL-03도 보관 상태의 다운로드를 허용한다. 관리 쪽은 조회와 함께 비활성화·폐기를 보관 상태에서도 허용하고, 생성·정책 변경·다시 활성화는 409다.                                                                                                                                                                                                                                            | (a) 권한 계약대로 모든 변경을 `ACTIVE`에서만 허용한다. 보관 중 링크가 새어도 Space나 Mount를 재활성화(`SPACE_UPDATE`·`MOUNT_MANAGE`)해야 끊을 수 있다. (b) 보관 중 공개 접근을 막고 재활성화 때 되살린다. 내부 멤버는 내려받는데 외부 링크만 멈춰 보관의 의미와 다르다.                                      |
| 5   | 만료 판정                | 만료 시각이 지난 `ACTIVE`·`DISABLED` 링크를 모든 판정과 응답에서 `EXPIRED`로 본다. SH-12 Worker가 저장 상태를 맞추고 `ShareLinkExpired`를 남긴다. 만료된 링크는 바꾸거나 다시 켤 수 없고, 상태 시각은 `expiresAt`이다.                                                                                                                                                                                                                 | (a) Worker가 바꾼 저장 상태만 본다. Worker 주기만큼 만료가 늦다. (b) 공개 접근에서 만료를 발견하면 저장한다. 읽기 경로에 쓰기가 생기고 관리 변경과 버전이 충돌한다. (c) `EXPIRED`를 저장하지 않고 계산만 한다. 상태 ENUM과 끝난 만료 설계, 보존 정리 기준과 맞지 않는다.                                            |
| 6   | 다운로드 한도와 집계          | 한도는 완료 수 기준이며 이르러도 상태를 바꾸지 않는다. 새 `DOWNLOAD` grant는 403 `SHARE_LIMIT_EXCEEDED`, 새 스트림 시작은 404다. 미리보기는 세지 않고, SH-04로 한도를 올리거나 없앨 수 있으며, 완료 수보다 낮추면 409 `SHARE_DOWNLOAD_LIMIT_TOO_SMALL`이다. grant 하나는 시도·완료를 한 번씩만 세고(grant 기록의 원자적 표시), 완료는 `completed < attempt`와 `completed < max` 조건으로 올린다. 동시에 끝난 스트림이 한도를 넘는 전송은 받아들이고 수는 한도에서 멈춘다. 다운로드 수는 Aggregate 버전 밖에서 집계 포트로 올린다. | (a) 한도에 이르면 `EXPIRED`로 바꾼다(Invite의 사용 한도 소진과 같음). 한도를 올려 다시 쓸 수 없고 검증·탐색까지 막힌다. (b) grant 발급 때 슬롯을 예약한다. 받기만 하고 쓰지 않은 grant가 슬롯을 잡아 예약 만료 처리가 필요하다. (c) 스트림 요청마다 센다. 이어받기와 재요청이 수를 부풀리고, 완료 수가 시도 수를 넘어 CHECK를 어길 수 있다. |
| 7   | 상태 전이의 멱등            | 이미 목표 상태인 비활성화·다시 활성화는 버전을 대조한 뒤 저장하지 않고 200과 현재 ETag를 반환한다. 끝난 링크의 폐기는 버전과 관계없이 204다(`.llm`의 반복 폐기 멱등).                                                                                                                                                                                                                                                                     | Invite처럼 끝난 링크의 폐기를 409로 한다. `.llm`과 어긋나고, 첫 응답을 잃은 재시도가 412나 409가 된다.                                                                                                                                                  |
| 8   | 관리 입력·응답과 목록 조건      | `title`(테이블에만 있던 열)을 선택 입력과 관리 응답에 두고, 응답에 `target.lifecycleStatus`와 `createdBy`를 더한다. 목록에 `status`(기본 `ACTIVE`·`DISABLED`), `targetPublicId`, `createdBy` 조건을 두고 생성 시각 순으로 정렬한다. `shareUrl`은 웹 공유 화면의 상대 경로 `/share/{shareToken}`이다.                                                                                                                                        | `.llm` 예시의 필드만 두고 `title` 열을 지운다. 목록에 조건 없이 모든 상태를 담는다. `shareUrl`을 배포 설정의 웹 origin으로 만든 절대 URL로 준다.                                                                                                                    |
| 9   | 공개 응답 형식             | 검증 응답에 파일 링크의 공개 파일 항목(`file`)을 더한다. 공개 파일 항목에 `downloadAvailable`·`previewAvailable`·`previewKind`·`malwareWarning`을 두며, `WARN` 단계의 경고는 `malwareWarning`으로 알린다. 탐색은 `ACTIVE` 항목만 담고 `folder`와 공유 root 아래의 `ancestors`를 더하며, 조건과 기본값은 CT-01·02와 같다. 공유가 막힌 탐지 파일은 목록에 남기고 가용 값을 false로 둔다. grant의 `purpose`는 생략하면 `DOWNLOAD`이고, `PREVIEW`는 미리보기 상태가 `AVAILABLE`일 때만 발급한다.    | 파일 정보를 grant 발급 때만 준다. 탐지 파일을 목록에서 뺀다(저장 계층에서 거를 수 없어 페이지가 덜 찬다). 위치 표시 없이 클라이언트가 탐색 경로를 기억한다. API 설계 예시처럼 탐색 기본 정렬을 `NAME`·`ASC`로 둔다.                                                                                  |
| 10  | 공개 오류 코드와 확인 순서      | 링크 수준 실패는 `SHARE_NOT_FOUND`, 유효한 링크 안의 항목 수준 실패는 하나의 404 `SHARE_ITEM_NOT_FOUND`로 묶는다(`SHARE_BROWSE_OUT_OF_SCOPE` 대신). 비밀번호를 대상 상태보다 먼저 확인하고, 파일 링크의 탐색은 409 `SHARE_INVALID_TARGET`이다.                                                                                                                                                                                        | 범위 밖 항목만 `SHARE_BROWSE_OUT_OF_SCOPE`, 없는 항목은 `SHARE_NOT_FOUND`로 한다. 존재하는 PublicId를 가려낼 수 있고, 항목 하나를 못 찾았는데 링크 전체가 죽은 것처럼 보인다. 대상 상태를 먼저 확인하면 비밀번호 없이 대상이 휴지통에 있는지 알 수 있다.                                               |
| 11  | 공개 grant의 멱등 키       | 공개 다운로드 grant 발급에 `Idempotency-Key`를 요구하지 않는다. 발급에는 DB 부수 효과가 없고 응답은 재생할 수 없는 secret이라 같은 키의 재시도는 항상 409가 되며, 익명 요청마다 `idempotency_requests` 행이 24시간 남는다. 사용자 grant의 같은 질문은 Download 설계에서 함께 정한다.                                                                                                                                                                            | `.llm` 공통 계약대로 필수로 두고, 링크 내부 식별자를 actor 구획으로 쓴다.                                                                                                                                                                        |
| 12  | 공유 grant의 재검증        | 공유 grant의 정책 버전은 발급할 때의 링크 버전이다. 스트림은 Range 요청마다 링크의 유효 상태와 버전, FL-03, 공유 root 범위를 다시 확인한다. 정책·상태가 바뀌면(제목 변경 포함) 이미 발급한 grant가 다음 요청부터 거부되고, 방문자는 새 grant를 받는다.                                                                                                                                                                                                              | (a) 사용자 grant처럼 발급 시점의 정책으로 TTL 동안 유효하게 둔다. 폐기나 비밀번호 변경 뒤에도 최대 5분 동안 내려받을 수 있다. (b) 정책 항목별로 비교한다. 항목마다 비교 규칙이 필요하다.                                                                                                     |
| 13  | 접근 기록                | 성공한 공개 요청이 `last_accessed_at`을 갱신하되, 마지막 값에서 5분 이상 지났을 때만 조건부로 바꾼다. 링크 생성 시각보다 이른 값은 저장하지 않는다([저장소 기본값 4](../repositories/share-link-repositories.md#저장소-기본값)). 실패는 무시하고 버전은 바꾸지 않으며, 관리 응답에 `lastAccessedAt`으로 보인다. `ShareLinkAccessed` 이벤트는 소비자가 없으므로 v1에서 남기지 않는다.                                                                                                        | 요청마다 갱신하고 이벤트를 남긴다. 공개 읽기마다 쓰기와 Outbox 행이 생긴다. 접근 기록을 두지 않으면 오래 쓰지 않은 링크를 찾을 수 없다.                                                                                                                                      |
| 14  | 공개 요청 제한             | 기획서의 IP·token 기준 분당 30회를 비밀번호 확인 실패에 적용하고(IP와 token 해시 조합), 미등록·형식 오류 token은 IP 기준 분당 30회로 센다. 넘으면 그 범위의 공개 공유 요청을 429 `RATE_LIMITED`와 `Retry-After`로 거절한다. 성공한 요청은 IP 기준의 별도 상한(설정값)으로 센다. 제한 저장소 장애는 fail closed로 503이고, 차단은 감사 대상이다.                                                                                                                                      | 모든 요청을 IP·token 기준 분당 30회로 센다. 큰 폴더에서 파일을 하나씩 받는 방문자가 금방 막힌다.                                                                                                                                                           |
| 15  | 비밀번호 규칙과 멱등 지문       | 계정 비밀번호 등록 정책과 같이 8~128자, 공백만 된 값 거부, trim·정규화 없음으로 하고 `IPasswordHasher`로 해시한다. 공개 요청의 비밀번호는 생략할 수 있고, 보내면 공백만 된 값이 아니고 128자 이하여야 한다. 생성의 멱등 지문에는 비밀번호 원문 대신 유무만 넣는다.                                                                                                                                                                                                        | 4자 이상 PIN을 허용한다. 요청 제한만으로 추측을 막아야 한다. 지문에 비밀번호의 HMAC을 넣는다. 빠른 HMAC 값이 남아, 느린 비밀번호 해시를 우회하는 추측 대상이 된다.                                                                                                                   |
| 16  | 감사 범위                | 사용자의 생성·정책 변경·비활성화·다시 활성화·폐기, 대상 영구 삭제에 따른 시스템 폐기, 공개 요청 제한 차단과 비밀번호 실패 임계 초과를 AuditEvent로 남긴다. 만료와 성공한 공개 접근·grant 발급은 남기지 않는다. 기록에는 행위자, Space·Mount, 링크 PublicId, 대상 유형과 PublicId, 바뀐 정책 항목의 이름(값 아님), 결과를 담는다.                                                                                                                                                           | `.llm` 범위(생성·폐기·사용 거부)만 남긴다. 비밀번호 제거나 다운로드 허용 같은 노출 확대가 감사에 남지 않는다.                                                                                                                                                     |
| 17  | 영구 삭제 대상 링크의 행 정리    | `PURGED` 항목을 참조하는 링크 행은 TR-09가 메타데이터를 지우는 같은 실행에서 먼저 지운다. 사실상 `purgedAt` 뒤 30일 보존이며, 그 밖의 끝난 링크는 90일이다. 이력은 AuditEvent(1년)에 남는다.                                                                                                                                                                                                                                             | (a) 대상 외래 키를 `ON DELETE SET NULL`로 바꾸고 끝난 링크를 대상 없이 90일 보존한다. 대상 하나 CHECK를 상태별로 완화해야 한다. (b) 링크가 참조하는 동안 `PURGED` 메타데이터를 90일까지 남긴다. 콘텐츠 정리가 공유 보존 기간에 끌려간다.                                                             |

## 추가로 정할 항목

- **요청 제한 수치와 IP 경계.** 성공 요청 상한, 프록시 뒤 IP의 신뢰 경계, 여러 IP로 나눠 한 링크의 비밀번호를 시도하는 경우의 방어를 보안 설계에서 정한다.
- **비밀번호 확인 비용.** 공개 요청마다 비밀번호 해시를 확인한다. 탐색과 다운로드가 많은 링크에서 부담이 되면, 검증 뒤 짧게 쓰는 접근 token을 발급하는 방식을 검토한다.
- **공유 표시.** 파일·폴더 상세와 목록에 공유 링크가 있는지 표시할지 정한다.
- **미리보기 종류.** 공개 미리보기로 열 수 있는 종류와 active content의 처리는 미리보기 설계를 따른다.
- **Worker 설정.** SH-12·14의 실행 주기와 batch 크기는 Worker 설계에서 정한다.
- **Space 삭제 순서.** Space 삭제 완료 흐름에서 링크 행을 지우는 시점과 순서를 그 설계에서 정한다.
- **(제안) 생성자 표시명이 없을 때.** `users.display_name`은 null일 수 있는데 `createdBy`에는 `userPublicId`와 `displayName`만 있다. Core의 `ShareLinkCreatorDto.DisplayName`과 `ShareLinkReadSnapshot.CreatedByDisplayName`은 저장 값을 그대로 담도록 null을 허용해 두었다. (a) null로 내보내고 화면이 대체 문구를 쓴다(Membership 응답과 같다). (b) `userName`으로 대신한다. (c) `createdBy`에 `userName`을 더한다.
- **(제안) SH-12 batch의 장애 처리.** 문서는 버전 충돌만 건너뛴다고 정한다. 테스트는 TR-07처럼 그 밖의 실패(저장소 장애 등)에서 batch를 멈추고 실패를 반환해 다음 실행에서 다시 보도록 기대한다. (a) 이대로 멈춘다. (b) 그 링크만 건너뛰고 나머지를 계속 처리한 뒤 실패 수를 로그로 남긴다.

## 검증 기준

- **생성.** 201 응답에만 `shareToken`·`shareUrl`이 있고 목록·상세·로그·멱등 기록에는 없다. token 형식(`cs_share_`와 43자)과 해시 저장을 확인한다. 같은 키의 재시도는 409 `SECRET_RESPONSE_NOT_REPLAYABLE`과 `shareLinkPublicId`, 다른 입력은 409이고, 롤백된 요청은 멱등 기록을 남기지 않는다. 휴지통 처리 중이거나 조상이 `ACTIVE`가 아닌 대상은 409, 다른 Mount의 대상과 종류가 다른 대상은 404, `RESTRICT`·`QUARANTINE` 단계의 탐지 파일은 409이며 `WARN`에서는 성공한다. 같은 대상에 링크를 여러 개 만들 수 있다.
- **권한.** `FILES_READ`를 거부한 Mount에서는 `SHARES_*`가 있어도 404다. `SHARES_VIEW`만 있으면 변경이 404이고, `FILES_WRITE`는 필요하지 않다. 다운로드를 허용하는 링크는 `FILES_DOWNLOAD`가 없으면 생성·정책 변경·다시 활성화가 403이고 비활성화·폐기는 성공한다(기본값 1). 생성자가 탈퇴하거나 Mount 권한을 잃어도 링크가 동작한다(기본값 2).
- **변경.** 생략과 null의 구분, 빈 PATCH의 400, `password`와 `removePassword`를 함께 보낸 400, 지난 `expiresAt`의 400, 완료 수보다 낮춘 한도의 409, 바뀐 것 없는 요청의 같은 ETag, 오래된 `If-Match`의 412와 누락의 428을 확인한다. 다운로드가 진행되어도 ETag가 바뀌지 않고, PATCH가 다운로드 수를 덮어쓰지 않는다.
- **상태.** 상태 표의 모든 칸을 확인한다. 만료 시각만 지난 `ACTIVE` 링크는 Worker 전에도 상세에서 `EXPIRED`, 공개 접근 404, 변경 409다. 끝난 링크의 폐기는 오래된 ETag로도 204다(기본값 7). 보관된 Space·Mount에서 조회·비활성화·폐기는 성공하고 생성·정책 변경·다시 활성화는 409이며, 공개 접근은 계속된다(기본값 4).
- **공개 마스킹.** 형식이 틀린 token, 미등록, `DISABLED`·`REVOKED`·`EXPIRED`, `DELETING` Space, 휴지통에 있는 대상, 공유가 막힌 탐지 파일 링크가 status·code·message·details까지 같은 404 `SHARE_NOT_FOUND`다. 비밀번호가 틀리면 대상이 휴지통에 있어도 401이다(기본값 10). 공개 응답에 `no-store`·`no-referrer`가 있고, token이 접근 로그·trace·지표에 원문으로 남지 않는다.
- **탐색.** 공유 root와 그 하위 폴더는 탐색되고, root 밖의 폴더·다른 Mount의 폴더·없는 PublicId·휴지통의 폴더는 같은 404 `SHARE_ITEM_NOT_FOUND`다(기본값 10). 밖으로 옮긴 하위 폴더는 다음 요청부터 보이지 않는다. 처리 중인 항목은 숨기고 `ancestors`에 root 위의 폴더가 없다. 파일 링크의 탐색은 409다. cursor를 다른 링크·폴더·조건에 쓰면 400이다.
- **grant.** 다운로드·미리보기 비허용과 한도 도달은 403, 미리보기를 줄 수 없는 파일은 409, root 밖의 파일은 404, 저장소 객체가 없으면 404와 경고 로그다. 발급 뒤의 정책 변경·비활성화·폐기·만료·휴지통 이동·root 밖 이동·탐지가 다음 Range 요청부터 거부된다(기본값 12).
- **집계.** 이어받기와 TTL 안의 재요청은 시도와 완료를 한 번씩만 센다. 한도가 1일 때 먼저 끝난 다운로드 뒤에 시작한 스트림은 거부되고, 동시에 끝난 스트림이 있어도 완료 수는 1에서 멈추며 CHECK를 어기지 않는다. 집계 실패는 전송을 끊지 않고, 미리보기는 세지 않는다(기본값 6).
- **요청 제한.** 비밀번호를 연속으로 틀리면 그 IP의 그 링크 요청이 429가 되고, 다른 링크와 다른 IP는 영향을 받지 않는다. 제한 저장소 장애에서는 503이다(기본값 14).
- **내부.** Worker가 만료 링크를 `EXPIRED`로 바꾸고 이벤트를 남기며, 폐기와 겹치면 건너뛴다. 파일·폴더 PURGE가 대상 링크와 하위 항목의 링크를 폐기하고, TR-09가 그 링크 행을 메타데이터보다 먼저 지운다(기본값 17). 끝난 링크는 90일 뒤 지워지고 그 token은 404다.
