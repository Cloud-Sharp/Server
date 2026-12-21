namespace CloudSharp.Core.Common.Errors;

/// <summary>
/// 도메인 오류 코드 문자열 상수. <see cref="CloudSharpError"/> 메타데이터와
/// API 오류 매핑 카탈로그가 공유하는 단일 출처다. 새 코드는 반드시 여기에 추가한다.
/// </summary>
public static class ErrorCodes
{
    public static class Common
    {
        public const string CursorInvalid = "CURSOR_INVALID";
        public const string DependencyUnavailable = "DEPENDENCY_UNAVAILABLE";
        public const string PreconditionFailed = "PRECONDITION_FAILED";
        public const string PreconditionRequired = "PRECONDITION_REQUIRED";
        public const string RequestConflict = "REQUEST_CONFLICT";
        public const string ResourceNotFound = "RESOURCE_NOT_FOUND";
    }

    public static class Job
    {
        public const string SchemaUnsupported = "JOB_SCHEMA_UNSUPPORTED";
        public const string HandlerNotFound = "JOB_HANDLER_NOT_FOUND";
        public const string ProcessingFailed = "JOB_PROCESSING_FAILED";
        public const string LeaseLost = "JOB_LEASE_LOST";
        public const string Duplicate = "JOB_DUPLICATE";
    }

    public static class ShareLink
    {
        public const string PublicIdInvalid = "SHARE_PUBLIC_ID_INVALID";
        public const string StatusInvalid = "SHARE_STATUS_INVALID";
        public const string TargetTypeInvalid = "SHARE_TARGET_TYPE_INVALID";
        public const string TitleInvalid = "SHARE_TITLE_INVALID";
        public const string ExpiresAtInvalid = "SHARE_EXPIRES_AT_INVALID";
        public const string MaxDownloadCountInvalid = "SHARE_MAX_DOWNLOAD_COUNT_INVALID";
        public const string PurposeInvalid = "SHARE_PURPOSE_INVALID";
        public const string BatchSizeInvalid = "SHARE_BATCH_SIZE_INVALID";
        public const string ChangesRequired = "SHARE_CHANGES_REQUIRED";
        public const string InvalidState = "SHARE_INVALID_STATE";
        public const string InvalidTarget = "SHARE_INVALID_TARGET";
        public const string Revoked = "SHARE_REVOKED";
        public const string Expired = "SHARE_EXPIRED";
        public const string DownloadLimitTooSmall = "SHARE_DOWNLOAD_LIMIT_TOO_SMALL";
        public const string NotFound = "SHARE_NOT_FOUND";
        public const string ItemNotFound = "SHARE_ITEM_NOT_FOUND";
        public const string PasswordRequired = "SHARE_PASSWORD_REQUIRED";
        public const string PasswordInvalid = "SHARE_PASSWORD_INVALID";
        public const string DownloadDisabled = "SHARE_DOWNLOAD_DISABLED";
        public const string PreviewDisabled = "SHARE_PREVIEW_DISABLED";
        public const string LimitExceeded = "SHARE_LIMIT_EXCEEDED";
    }

    public static class Download
    {
        public const string FileUnavailable = "DOWNLOAD_FILE_UNAVAILABLE";
        public const string PreviewUnsupported = "PREVIEW_UNSUPPORTED";
    }

    public static class Idempotency
    {
        public const string ScopeInvalid = "INVALID_IDEMPOTENCY_SCOPE";
        public const string KeyInvalid = "INVALID_IDEMPOTENCY_KEY";
        public const string FingerprintInvalid = "INVALID_IDEMPOTENCY_FINGERPRINT";
        public const string OperationIdInvalid = "INVALID_IDEMPOTENCY_OPERATION_ID";
        public const string AttemptIdInvalid = "INVALID_IDEMPOTENCY_ATTEMPT_ID";
        public const string KeyReused = "IDEMPOTENCY_KEY_REUSED";
        public const string RequestInProgress = "IDEMPOTENCY_REQUEST_IN_PROGRESS";
    }

    public static class Auth
    {
        public const string TokenRequired = "AUTH_TOKEN_REQUIRED";
        public const string TokenInvalid = "AUTH_TOKEN_INVALID";
        public const string TokenTypeNotAllowed = "AUTH_TOKEN_TYPE_NOT_ALLOWED";
        public const string SpaceNotFound = "AUTH_SPACE_NOT_FOUND";
        public const string SpaceAccessDenied = "AUTH_SPACE_ACCESS_DENIED";
        public const string SpaceStateNotAllowed = "AUTH_SPACE_STATE_NOT_ALLOWED";
        public const string SpacePermissionDenied = "AUTH_SPACE_PERMISSION_DENIED";
    }

    public static class Admin
    {
        public const string AuthorizationContextRequired = "ADMIN_AUTHORIZATION_CONTEXT_REQUIRED";
        public const string ReasonRequired = "ADMIN_REASON_REQUIRED";
    }

    public static class User
    {
        public const string InvalidEmail = "USER_INVALID_EMAIL";
        public const string NameInvalid = "USER_NAME_INVALID";
        public const string DisplayNameInvalid = "USER_DISPLAY_NAME_INVALID";
        public const string PasswordInvalid = "USER_PASSWORD_INVALID";
        public const string PasswordMismatch = "USER_PASSWORD_MISMATCH";
        public const string InvalidRole = "USER_INVALID_ROLE";
        public const string InvalidStatus = "USER_INVALID_STATUS";
        public const string Deleted = "USER_DELETED";
        public const string InvalidState = "USER_INVALID_STATE";
        public const string EmailConflict = "USER_EMAIL_CONFLICT";
        public const string NameConflict = "USER_NAME_CONFLICT";
    }

    public static class Space
    {
        public const string PublicIdInvalid = "SPACE_PUBLIC_ID_INVALID";
        public const string NameInvalid = "SPACE_NAME_INVALID";
        public const string OwnerInvalid = "SPACE_OWNER_INVALID";
        public const string Archived = "SPACE_ARCHIVED";
        public const string Inactive = "SPACE_INACTIVE";
        public const string InvalidState = "SPACE_INVALID_STATE";
        public const string QuotaInvalid = "SPACE_QUOTA_INVALID";
        public const string QuotaExceeded = "SPACE_QUOTA_EXCEEDED";
        public const string QuotaTooSmall = "SPACE_QUOTA_TOO_SMALL";
        public const string StorageAmountInvalid = "SPACE_STORAGE_AMOUNT_INVALID";
        public const string ReservationInvalid = "SPACE_RESERVATION_INVALID";
        public const string TransferTargetInvalid = "SPACE_TRANSFER_TARGET_INVALID";
        public const string ActorRequired = "SPACE_ACTOR_REQUIRED";
        public const string AuthorizationContextRequired = "SPACE_AUTHORIZATION_CONTEXT_REQUIRED";
        public const string ExpectedVersionInvalid = "SPACE_EXPECTED_VERSION_INVALID";
        public const string ListLimitInvalid = "SPACE_LIST_LIMIT_INVALID";
        public const string ListCursorInvalid = "SPACE_LIST_CURSOR_INVALID";
        public const string ListSortInvalid = "SPACE_LIST_SORT_INVALID";
    }

    public static class SpaceRole
    {
        public const string SpaceIdInvalid = "SPACE_ROLE_SPACE_ID_INVALID";
        public const string SystemKeyInvalid = "SPACE_ROLE_SYSTEM_KEY_INVALID";
        public const string InvalidState = "SPACE_ROLE_INVALID_STATE";
    }

    public static class SpaceMembership
    {
        public const string NotFound = "MEMBER_NOT_FOUND";
        public const string PublicIdInvalid = "MEMBER_PUBLIC_ID_INVALID";
        public const string SpaceIdInvalid = "MEMBER_SPACE_ID_INVALID";
        public const string UserIdInvalid = "MEMBER_USER_ID_INVALID";
        public const string AssignedByInvalid = "MEMBER_ASSIGNED_BY_INVALID";
        public const string RoleInvalid = "MEMBER_INVALID_ROLE";
        public const string InvalidState = "MEMBER_INVALID_STATE";
        public const string Inactive = "MEMBER_INACTIVE";
    }

    public static class SpaceInvite
    {
        public const string NotFound = "INVITE_NOT_FOUND";
        public const string PublicIdInvalid = "INVITE_PUBLIC_ID_INVALID";
        public const string TokenInvalid = "INVITE_TOKEN_INVALID";
        public const string SpaceIdInvalid = "INVITE_SPACE_ID_INVALID";
        public const string CreatedByInvalid = "INVITE_CREATED_BY_INVALID";
        public const string TokenHashInvalid = "INVITE_TOKEN_HASH_INVALID";
        public const string ExpiresAtInvalid = "INVITE_EXPIRES_AT_INVALID";
        public const string MaxUsesInvalid = "INVITE_MAX_USES_INVALID";
        public const string InvalidState = "INVITE_INVALID_STATE";
        public const string Revoked = "INVITE_REVOKED";
        public const string Expired = "INVITE_EXPIRED";
        public const string UsageExhausted = "INVITE_USAGE_EXHAUSTED";
    }

    public static class Mount
    {
        public const string Archived = "MOUNT_ARCHIVED";
        public const string PublicIdInvalid = "MOUNT_PUBLIC_ID_INVALID";
        public const string SpaceIdInvalid = "MOUNT_SPACE_ID_INVALID";
        public const string NameInvalid = "MOUNT_NAME_INVALID";
        public const string VisibilityInvalid = "MOUNT_VISIBILITY_INVALID";
        public const string TargetTypeInvalid = "MOUNT_GRANT_TARGET_TYPE_INVALID";
        public const string TargetIdInvalid = "MOUNT_GRANT_TARGET_ID_INVALID";
        public const string PermissionsInvalid = "MOUNT_PERMISSIONS_INVALID";
        public const string GrantsInvalid = "MOUNT_GRANTS_INVALID";
        public const string SettingsRequired = "MOUNT_SETTINGS_REQUIRED";
        public const string InvalidState = "MOUNT_INVALID_STATE";
        public const string ExpectedVersionInvalid = "MOUNT_EXPECTED_VERSION_INVALID";
        public const string ListLimitInvalid = "MOUNT_LIST_LIMIT_INVALID";
        public const string ListSortInvalid = "MOUNT_LIST_SORT_INVALID";
        public const string PreviewInputRequired = "MOUNT_PREVIEW_INPUT_REQUIRED";
        public const string AuthorizationContextRequired = "MOUNT_AUTHORIZATION_CONTEXT_REQUIRED";
    }

    public static class Content
    {
        public const string InvalidReference = "CONTENT_INVALID_REFERENCE";
        public const string InvalidState = "CONTENT_INVALID_STATE";
        public const string ListLimitInvalid = "CONTENT_LIST_LIMIT_INVALID";
        public const string ListSortInvalid = "CONTENT_LIST_SORT_INVALID";
        public const string ListTypeInvalid = "CONTENT_LIST_TYPE_INVALID";
        public const string NameConflict = "CONTENT_NAME_CONFLICT";
        public const string NameInvalid = "CONTENT_NAME_INVALID";
        public const string SearchConditionRequired = "CONTENT_SEARCH_CONDITION_REQUIRED";
        public const string SearchCriteriaRequired = "CONTENT_SEARCH_CRITERIA_REQUIRED";
        public const string SearchLifecycleStatusInvalid = "CONTENT_SEARCH_LIFECYCLE_STATUS_INVALID";
        public const string SearchRelevanceDirectionInvalid = "CONTENT_SEARCH_RELEVANCE_DIRECTION_INVALID";
        public const string SearchRelevanceTextRequired = "CONTENT_SEARCH_RELEVANCE_TEXT_REQUIRED";
        public const string SearchTagCountInvalid = "CONTENT_SEARCH_TAG_COUNT_INVALID";
        public const string SearchTagPublicIdInvalid = "CONTENT_SEARCH_TAG_PUBLIC_ID_INVALID";
        public const string SearchTagPublicIdsRequired = "CONTENT_SEARCH_TAG_PUBLIC_IDS_REQUIRED";
        public const string SearchTermCountInvalid = "CONTENT_SEARCH_TERM_COUNT_INVALID";
        public const string SearchTextLengthInvalid = "CONTENT_SEARCH_TEXT_LENGTH_INVALID";
    }

    public static class Folder
    {
        public const string ChangesRequired = "FOLDER_CHANGES_REQUIRED";
        public const string Cycle = "FOLDER_CYCLE";
        public const string DepthExceeded = "FOLDER_DEPTH_EXCEEDED";
        public const string ExpectedVersionInvalid = "FOLDER_EXPECTED_VERSION_INVALID";
        public const string InvalidStatus = "FOLDER_INVALID_STATUS";
        public const string NameConflict = "FOLDER_NAME_CONFLICT";
    }

    public static class File
    {
        public const string ChangesRequired = "FILE_CHANGES_REQUIRED";
        public const string ExpectedVersionInvalid = "FILE_EXPECTED_VERSION_INVALID";
        public const string InvalidStatus = "FILE_INVALID_STATUS";
        public const string MalwareRestricted = "FILE_MALWARE_RESTRICTED";
        public const string MetadataInvalid = "FILE_METADATA_INVALID";
        public const string NameConflict = "FILE_NAME_CONFLICT";
        public const string Quarantined = "FILE_QUARANTINED";
        public const string ScanStatusInvalid = "FILE_SCAN_STATUS_INVALID";
        public const string StorageInvalid = "FILE_STORAGE_INVALID";
        public const string StorageMissing = "FILE_STORAGE_MISSING";
    }

    public static class FileAnalysis
    {
        public const string InvalidState = "ANALYSIS_INVALID_STATE";
        public const string RetryExhausted = "ANALYSIS_RETRY_EXHAUSTED";
        public const string ScanDisabled = "ANALYSIS_SCAN_DISABLED";
        public const string SchemaInvalid = "ANALYSIS_SCHEMA_INVALID";
        public const string ProviderFailed = "ANALYSIS_PROVIDER_FAILED";
        public const string Timeout = "ANALYSIS_TIMEOUT";
        public const string Unsupported = "ANALYSIS_UNSUPPORTED";
        public const string TargetUnavailable = "ANALYSIS_TARGET_UNAVAILABLE";
        public const string ScanIncomplete = "ANALYSIS_SCAN_INCOMPLETE";
    }

    public static class Trash
    {
        public const string InvalidState = "TRASH_INVALID_STATE";
        public const string OperationConflict = "TRASH_OPERATION_CONFLICT";
        public const string OperationPublicIdInvalid = "TRASH_OPERATION_PUBLIC_ID_INVALID";
        public const string RestoreNameConflict = "TRASH_RESTORE_NAME_CONFLICT";
        public const string RetryExhausted = "TRASH_RETRY_EXHAUSTED";
        public const string StorageDeleteFailed = "TRASH_STORAGE_DELETE_FAILED";
        public const string TargetTypeInvalid = "TRASH_TARGET_TYPE_INVALID";
        public const string WorkerIdInvalid = "TRASH_WORKER_ID_INVALID";
    }

    public static class Tag
    {
        public const string NameInvalid = "TAG_NAME_INVALID";
        public const string NameConflict = "TAG_NAME_CONFLICT";
        public const string InvalidColor = "TAG_INVALID_COLOR";
        public const string InvalidStatus = "TAG_INVALID_STATUS";
        public const string SpaceMismatch = "TAG_SPACE_MISMATCH";
        public const string AutoTagKeyInvalid = "TAG_AUTO_TAG_KEY_INVALID";

        /// <summary>자동 태그 키 유일성 위반의 내부 코드다. 자동 태그 반영은 이 충돌을 반영 재시도로 처리한다.</summary>
        public const string AutoTagKeyConflict = "TAG_AUTO_TAG_KEY_CONFLICT";
        public const string FileTagInvalid = "FILE_TAG_INVALID";
        public const string FileTagConflict = "FILE_TAG_CONFLICT";
        public const string ChangesRequired = "TAG_CHANGES_REQUIRED";
        public const string ExpectedVersionInvalid = "TAG_EXPECTED_VERSION_INVALID";
        public const string PublicIdInvalid = "TAG_PUBLIC_ID_INVALID";
        public const string ListLimitInvalid = "TAG_LIST_LIMIT_INVALID";
        public const string ListSortInvalid = "TAG_LIST_SORT_INVALID";
        public const string SourceTagPublicIdsInvalid = "TAG_SOURCE_TAG_PUBLIC_IDS_INVALID";
        public const string FileTagPublicIdsInvalid = "FILE_TAG_PUBLIC_IDS_INVALID";
    }

    public static class Session
    {
        public const string TokenHashInvalid = "TOKEN_HASH_INVALID";
        public const string AuthInvalidCredentials = "AUTH_INVALID_CREDENTIALS";
        public const string AuthSessionInvalid = "AUTH_SESSION_INVALID";
        public const string AuthSessionExpired = "AUTH_SESSION_EXPIRED";
        public const string AuthUserInactive = "AUTH_USER_INACTIVE";
        public const string AuthSessionInvalidState = "AUTH_SESSION_INVALID_STATE";
    }
}
