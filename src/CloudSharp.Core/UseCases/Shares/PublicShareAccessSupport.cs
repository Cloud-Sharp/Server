using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Abstractions.Auth;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Tokens;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Policies.FileSafety;
using CloudSharp.Core.UseCases.Files;
using CloudSharp.Core.UseCases.Files.Dtos;
using CloudSharp.Core.UseCases.Shares.Dtos;
using FluentResults;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.UseCases.Shares;

/// <summary>SH-08~11이 공유하는 공개 접근 규칙이다. 링크 수준 실패는 원인과 관계없이 같은 SHARE_NOT_FOUND다.</summary>
internal static class PublicShareAccessSupport
{
    private const int TokenBodyLength = 43;
    private static readonly string ShareTokenPrefix = TokenPrefixes.Get(TokenKind.ShareLink);

    /// <summary>
    /// token 형식 검사, token 해시 조회, 유효 상태와 Space 상태 확인, 비밀번호 확인, 대상과 조상 상태 확인까지를
    /// 차례로 수행한다. 비밀번호를 모르는 요청자는 대상 상태를 알 수 없다.
    /// </summary>
    internal static async Task<Result<ShareLinkAccessSnapshot>> ResolveAsync(
        string shareToken,
        string? password,
        IShareLinkAccessReader accessReader,
        ITokenHasher tokenHasher,
        IPasswordHasher passwordHasher,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var hashResult = HashToken(shareToken, tokenHasher);
        if (hashResult.IsFailed)
        {
            return Result.Fail<ShareLinkAccessSnapshot>(hashResult.Errors);
        }

        var readResult = await accessReader.FindByTokenHashAsync(hashResult.Value, cancellationToken);
        if (readResult.IsFailed)
        {
            return Result.Fail<ShareLinkAccessSnapshot>(readResult.Errors);
        }

        var snapshot = readResult.Value;
        if (snapshot is null
            || snapshot.Link.GetEffectiveStatus(now) != ShareLinkStatus.Active
            || snapshot.SpaceStatus is not (SpaceStatus.Active or SpaceStatus.Archived))
        {
            return Result.Fail<ShareLinkAccessSnapshot>(ShareLinkError.NotFound());
        }

        var passwordResult = ConfirmPassword(snapshot.Link, password, passwordHasher);
        if (passwordResult.IsFailed)
        {
            return Result.Fail<ShareLinkAccessSnapshot>(passwordResult.Errors);
        }

        return HasActiveTarget(snapshot)
            ? Result.Ok(snapshot)
            : Result.Fail<ShareLinkAccessSnapshot>(ShareLinkError.NotFound());
    }

    /// <summary>형식이 맞지 않는 token은 미등록 token과 같은 404이며 해시 조회를 하지 않는다.</summary>
    private static bool IsWellFormedToken(string? token)
    {
        if (token is null
            || token.Length != ShareTokenPrefix.Length + TokenBodyLength
            || !token.StartsWith(ShareTokenPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var character in token.AsSpan(ShareTokenPrefix.Length))
        {
            if (!char.IsAsciiLetterOrDigit(character) && character is not '-' and not '_')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>대상이나 조상 폴더가 ACTIVE가 아니면 링크는 남아 있지만 동작하지 않는다.</summary>
    internal static bool HasActiveTarget(ShareLinkAccessSnapshot snapshot) =>
        snapshot.Target.Status == ContentLifecycleStatus.Active
        && snapshot.Ancestors.All(ancestor => ancestor.Status == ContentLifecycleStatus.Active);

    /// <summary>비밀번호가 없는 링크에 보낸 비밀번호는 무시한다.</summary>
    internal static Result ConfirmPassword(ShareLink link, string? password, IPasswordHasher passwordHasher)
    {
        if (link.PasswordHash is not { } passwordHash)
        {
            return Result.Ok();
        }

        return password is null
            ? Result.Fail(ShareLinkError.PasswordRequired())
            : passwordHasher.Verify(passwordHash, password)
                ? Result.Ok()
                : Result.Fail(ShareLinkError.PasswordInvalid());
    }

    /// <summary>
    /// SH-10·11에서 공유 범위와 FL-03(SHARE)을 확인한다. 접근 거부는 호출 경로별로 가릴 수 있도록
    /// null을 반환하고, 설정 조회 장애는 그대로 전파한다.
    /// </summary>
    internal static async Task<Result<FileAccessTarget?>> ResolveSharedFileAsync(
        ShareLink link,
        FileAccessReadSnapshot? snapshot,
        Guid filePublicId,
        long? fileId,
        IMalwareScanPolicyReader scanPolicyReader,
        CancellationToken cancellationToken)
    {
        if (snapshot is not { File: var file }
            || (fileId is { } expectedId && file.Id != expectedId)
            || file.PublicId != filePublicId
            || file.MountId != link.MountId
            || file.SpaceId != link.SpaceId
            || FileSourceAccessPolicy.CheckStatus(snapshot).IsFailed)
        {
            return Result.Ok<FileAccessTarget?>(null);
        }

        var policyResult = await scanPolicyReader.ReadAsync(cancellationToken);
        if (policyResult.IsFailed)
        {
            return Result.Fail<FileAccessTarget?>(policyResult.Errors);
        }

        var access = FileSourceAccessPolicy.Evaluate(snapshot, FileAccessPurpose.Share, policyResult.Value);
        if (access.IsFailed)
        {
            return Result.Ok<FileAccessTarget?>(null);
        }

        var target = access.Value;
        var inScope = link.Target.Type == ShareLinkTargetType.File
            ? link.Target.FileId == target.FileId
            : link.Target.FolderId is long rootId && target.AncestorFolderIds.Contains(rootId);
        return Result.Ok(inScope ? target : null);
    }

    /// <summary>파일 링크의 공개 파일 항목이다. 공유가 막힌 파일은 링크 수준 404로 가린다.</summary>
    internal static async Task<Result<PublicShareFileEntryDto>> ReadFileEntryAsync(
        File file,
        ShareLink link,
        IMalwareScanPolicyReader scanPolicyReader,
        IFileAnnotationReader annotationReader,
        CancellationToken cancellationToken)
    {
        var policyResult = await scanPolicyReader.ReadAsync(cancellationToken);
        if (policyResult.IsFailed)
        {
            return Result.Fail<PublicShareFileEntryDto>(policyResult.Errors);
        }

        if (file.CanShare(policyResult.Value).IsFailed)
        {
            return Result.Fail<PublicShareFileEntryDto>(ShareLinkError.NotFound());
        }

        var annotationsResult = await annotationReader.ReadAsync([file.Id], cancellationToken);
        if (annotationsResult.IsFailed)
        {
            return Result.Fail<PublicShareFileEntryDto>(annotationsResult.Errors);
        }

        return Result.Ok(ToFileEntry(
            file, link, policyResult.Value, FileUseCaseSupport.GetAnnotationsOrEmpty(annotationsResult.Value, file.Id)));
    }

    internal static PublicShareFileEntryDto ToFileEntry(
        FileEntryReadSnapshot entry,
        ShareLink link,
        MalwareScanPolicy scanPolicy,
        FileAnnotationSnapshot annotations)
    {
        var availability = EvaluateAvailability(
            link, entry.LifecycleStatus, entry.ScanStatus, entry.MalwareReleasedAt, scanPolicy, annotations);
        return BuildEntry(
            entry.PublicId, entry.Name, entry.UpdatedAt, entry.SizeBytes, entry.MimeType, availability);
    }

    internal static PublicShareFileEntryDto ToFileEntry(
        File file,
        ShareLink link,
        MalwareScanPolicy scanPolicy,
        FileAnnotationSnapshot annotations)
    {
        var availability = EvaluateAvailability(
            link, file.LifecycleStatus, file.ScanStatus, file.MalwareReleasedAt, scanPolicy, annotations);
        return BuildEntry(file.PublicId, file.Name, file.UpdatedAt, file.SizeBytes, file.MimeType, availability);
    }

    /// <summary>성공한 요청의 접근 시각은 best-effort로 갱신한다. 실패는 무시하고 링크 버전은 바꾸지 않는다.</summary>
    internal static async Task TouchAccessAsync(
        IShareLinkDownloadCounter downloadCounter,
        long shareLinkId,
        DateTimeOffset accessedAt,
        CancellationToken cancellationToken)
    {
        await downloadCounter.TouchAccessAsync(shareLinkId, accessedAt, cancellationToken);
    }

    private static Result<TokenHash> HashToken(string shareToken, ITokenHasher tokenHasher)
    {
        if (!IsWellFormedToken(shareToken))
        {
            return Result.Fail<TokenHash>(ShareLinkError.NotFound());
        }

        var hashResult = TokenHash.Create(tokenHasher.Hash(shareToken));
        return hashResult.IsFailed ? Result.Fail<TokenHash>(ShareLinkError.NotFound()) : hashResult;
    }

    private static (bool DownloadAvailable, bool PreviewAvailable, string? PreviewKind, bool MalwareWarning) EvaluateAvailability(
        ShareLink link,
        ContentLifecycleStatus lifecycleStatus,
        FileScanStatus scanStatus,
        DateTimeOffset? malwareReleasedAt,
        MalwareScanPolicy scanPolicy,
        FileAnnotationSnapshot annotations)
    {
        var accessStatus = FileAccessPolicy.Evaluate(scanStatus, malwareReleasedAt, scanPolicy);
        var shareable = accessStatus is FileAccessStatus.Available or FileAccessStatus.Warning;
        var preview = FilePreviewPolicy.Evaluate(lifecycleStatus, accessStatus, annotations);
        return (
            shareable && link.AllowDownload
                && (link.MaxDownloadCount is null || link.DownloadCompletedCount < link.MaxDownloadCount),
            shareable && link.AllowPreview && preview.Status == FilePreviewStatus.Available,
            shareable && preview.Status == FilePreviewStatus.Available ? preview.Kind : null,
            accessStatus == FileAccessStatus.Warning);
    }

    private static PublicShareFileEntryDto BuildEntry(
        Guid publicId,
        string name,
        DateTimeOffset updatedAt,
        long sizeBytes,
        string? mimeType,
        (bool DownloadAvailable, bool PreviewAvailable, string? PreviewKind, bool MalwareWarning) availability) =>
        new(
            publicId,
            name,
            updatedAt,
            sizeBytes,
            mimeType,
            availability.DownloadAvailable,
            availability.PreviewAvailable,
            availability.PreviewKind,
            availability.MalwareWarning);
}
