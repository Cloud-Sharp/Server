# FileSafety

## 원문 접근 정책 (FL-03)

`FileSourceAccessPolicy.Evaluate`는 파일·조상·Space·Mount의 현재 상태, 용도와 스캔 설정으로 접근을 판정한다.
성공 결과인 `FileAccessTarget`은 한 번의 판정에만 사용하는 내부 값이다. 저장소 정보와 내부 ID를 응답이나 로그에 노출하지 않는다.

호출자는 인가 범위 또는 grant와 조회한 파일의 식별자를 대조하고, `CheckStatus`가 성공했을 때만 스캔 설정을 읽는다.
공유 링크에서는 다운로드와 미리보기 모두 `FileAccessPurpose.Share`를 사용하고 링크 대상이나 공유 root를 별도로 확인한다.

[정책 계약](../../../../docs/use-cases/file-use-cases.md#접근-판정-fl-03) · [정책 및 호출자 테스트 명세](../../../../docs/tests/core/file-test-cases.yaml)
