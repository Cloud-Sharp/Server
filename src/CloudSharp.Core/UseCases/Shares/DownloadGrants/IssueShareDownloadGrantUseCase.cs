using CloudSharp.Core.Abstractions.Auth;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Abstractions.Storage;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Common.Tokens;
using CloudSharp.Core.Domain.Downloads;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.ShareLinks;
using FluentResults;
using CloudSharp.Core.UseCases.Files;
using CloudSharp.Core.UseCases.Files.Dtos;
using CloudSharp.Core.UseCases.Shares.Dtos;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.UseCases.Shares.DownloadGrants;

public sealed class IssueShareDownloadGrantUseCase : IUseCase<IssueShareDownloadGrantCommand, ShareDownloadGrantDto>
{
    private static readonly TimeSpan GrantLifetime = TimeSpan.FromMinutes(5);

    private IShareLinkAccessReader AccessReader { get; } = null!;
    private ITokenHasher TokenHasher { get; } = null!;
    private IPasswordHasher PasswordHasher { get; } = null!;
    private IShareLinkDownloadCounter DownloadCounter { get; } = null!;
    private IFileAccessReader FileReader { get; } = null!;
    private IMalwareScanPolicyReader ScanPolicyReader { get; } = null!;
    private IFileAnnotationReader Annotations { get; } = null!;
    private IFileStorageObjectChecker Storage { get; } = null!;
    private IShareDownloadGrantStore Grants { get; } = null!;
    private ITokenIssuer TokenIssuer { get; } = null!;
    private IClock Clock { get; } = null!;

    public IssueShareDownloadGrantUseCase() { }

    public IssueShareDownloadGrantUseCase(
        IShareLinkAccessReader accessReader,
        ITokenHasher tokenHasher,
        IPasswordHasher passwordHasher,
        IShareLinkDownloadCounter downloadCounter,
        IFileAccessReader fileReader,
        IMalwareScanPolicyReader scanPolicyReader,
        IFileAnnotationReader annotations,
        IFileStorageObjectChecker storage,
        IShareDownloadGrantStore grants,
        ITokenIssuer tokenIssuer,
        IClock clock)
    {
        AccessReader = accessReader;
        TokenHasher = tokenHasher;
        PasswordHasher = passwordHasher;
        DownloadCounter = downloadCounter;
        FileReader = fileReader;
        ScanPolicyReader = scanPolicyReader;
        Annotations = annotations;
        Storage = storage;
        Grants = grants;
        TokenIssuer = tokenIssuer;
        Clock = clock;
    }

    public async Task<Result<ShareDownloadGrantDto>> ExecuteAsync(
        IssueShareDownloadGrantCommand input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new IssueShareDownloadGrantCommandValidator().Validate(input);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<ShareDownloadGrantDto>();
        }

        if (AccessReader is null || TokenHasher is null || PasswordHasher is null || DownloadCounter is null
            || FileReader is null || ScanPolicyReader is null || Annotations is null || Storage is null
            || Grants is null || TokenIssuer is null || Clock is null)
        {
            return Result.Fail<ShareDownloadGrantDto>(CommonError.DependencyUnavailable());
        }

        var now = Clock.UtcNow;
        var resolveResult = await PublicShareAccessSupport.ResolveAsync(
            input.ShareToken, input.Password, AccessReader, TokenHasher, PasswordHasher, now, cancellationToken);
        if (resolveResult.IsFailed)
        {
            return Result.Fail<ShareDownloadGrantDto>(resolveResult.Errors);
        }

        var link = resolveResult.Value.Link;

        // 링크 정책을 파일보다 먼저 보므로 거부 결과는 요청한 파일의 존재와 무관하다.
        if (input.Purpose == DownloadGrantPurpose.Download)
        {
            if (!link.AllowDownload)
            {
                return Result.Fail<ShareDownloadGrantDto>(ShareLinkError.DownloadDisabled());
            }

            if (link.MaxDownloadCount is { } limit && link.DownloadCompletedCount >= limit)
            {
                return Result.Fail<ShareDownloadGrantDto>(ShareLinkError.LimitExceeded());
            }
        }
        else if (!link.AllowPreview)
        {
            return Result.Fail<ShareDownloadGrantDto>(ShareLinkError.PreviewDisabled());
        }

        // 요청한 파일이 링크 안에서 찾을 수 없으면 원인과 링크 종류와 무관하게 항목 수준 404다.
        var readResult = await FileReader!.FindByPublicIdAsync(link.MountId, input.FilePublicId, cancellationToken);
        if (readResult.IsFailed)
        {
            return Result.Fail<ShareDownloadGrantDto>(readResult.Errors);
        }

        var policyResult = await ScanPolicyReader!.ReadAsync(cancellationToken);
        if (policyResult.IsFailed)
        {
            return Result.Fail<ShareDownloadGrantDto>(policyResult.Errors);
        }

        var scanPolicy = policyResult.Value;
        var file = readResult.Value?.File;
        if (file is null
            || !PublicShareAccessSupport.IsShareableFile(link, readResult.Value, null, input.FilePublicId, scanPolicy))
        {
            return Result.Fail<ShareDownloadGrantDto>(ShareLinkError.ItemNotFound());
        }

        if (input.Purpose == DownloadGrantPurpose.Preview)
        {
            var previewResult = await ConfirmPreviewableAsync(file, scanPolicy, cancellationToken);
            if (previewResult.IsFailed)
            {
                return Result.Fail<ShareDownloadGrantDto>(previewResult.Errors);
            }
        }

        var storageResult = await Storage!.ExistsAsync(file.StorageProvider, file.StorageObjectKey, cancellationToken);
        if (storageResult.IsFailed)
        {
            return Result.Fail<ShareDownloadGrantDto>(storageResult.Errors);
        }

        if (!storageResult.Value)
        {
            // 저장소 객체가 없으면 링크가 가리키는 파일 자체가 없으므로 파일 링크는 링크 수준, 폴더 링크는 항목 수준 404다.
            var notFound = link.Target.Type == ShareLinkTargetType.File
                ? ShareLinkError.NotFound()
                : ShareLinkError.ItemNotFound();
            return Result.Fail<ShareDownloadGrantDto>(notFound);
        }

        var issued = TokenIssuer!.Issue(TokenKind.DownloadGrant);
        var hashResult = TokenHash.Create(issued.HashedToken);
        if (hashResult.IsFailed)
        {
            return Result.Fail<ShareDownloadGrantDto>(hashResult.Errors);
        }

        var expiresAt = now.Add(GrantLifetime);
        var registration = new ShareDownloadGrantRegistration(
            Guid.CreateVersion7(),
            link.Id,
            file.Id,
            file.PublicId,
            hashResult.Value,
            input.Purpose,
            link.Version,
            now,
            expiresAt);
        var storeResult = await Grants!.StoreAsync(registration, cancellationToken);
        if (storeResult.IsFailed)
        {
            return Result.Fail<ShareDownloadGrantDto>(storeResult.Errors);
        }

        await PublicShareAccessSupport.TouchAccessAsync(DownloadCounter, link.Id, now, cancellationToken);
        return Result.Ok(new ShareDownloadGrantDto(
            issued.PlainToken,
            expiresAt,
            PublicShareAccessSupport.HasMalwareWarning(file, scanPolicy)));
    }

    /// <summary>PREVIEW grant는 미리보기 상태가 AVAILABLE이고 inline으로 열 수 있는 종류일 때만 발급한다.</summary>
    private async Task<Result> ConfirmPreviewableAsync(
        File file,
        MalwareScanPolicy scanPolicy,
        CancellationToken cancellationToken)
    {
        var annotationsResult = await Annotations!.ReadAsync([file.Id], cancellationToken);
        if (annotationsResult.IsFailed)
        {
            return Result.Fail(annotationsResult.Errors);
        }

        var preview = FilePreviewPolicy.Evaluate(
            file.LifecycleStatus,
            file.GetAccessStatus(scanPolicy),
            FileUseCaseSupport.GetAnnotationsOrEmpty(annotationsResult.Value, file.Id));
        return preview.Status == FilePreviewStatus.Available
            ? Result.Ok()
            : Result.Fail(new ContentError(
                ErrorCodes.Download.PreviewUnsupported, "The file cannot be previewed inline."));
    }
}
