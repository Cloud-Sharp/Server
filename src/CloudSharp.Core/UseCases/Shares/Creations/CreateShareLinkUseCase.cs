using CloudSharp.Core.Abstractions.Auth;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Abstractions.Persistence.Spaces;
using CloudSharp.Core.Abstractions.Persistence.Users;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Common.Tokens;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Policies.Authorization;
using FluentResults;
using CloudSharp.Core.UseCases.Files;
using CloudSharp.Core.UseCases.Folders;
using CloudSharp.Core.UseCases.Shares.Dtos;
using ShareTarget = CloudSharp.Core.Domain.ShareLinks.ShareLinkTarget;

namespace CloudSharp.Core.UseCases.Shares.Creations;

public sealed class CreateShareLinkUseCase : IUseCase<CreateShareLinkCommand, CreateShareLinkResultDto>
{
    private IContentTreeLock TreeLock { get; } = null!;
    private ISpaceAuthorizationReader SpaceReader { get; } = null!;
    private IUserRepository UserRepository { get; } = null!;
    private IFolderReader FolderReader { get; } = null!;
    private IFolderAncestryReader AncestryReader { get; } = null!;
    private IFileAccessReader FileReader { get; } = null!;
    private IMalwareScanPolicyReader ScanPolicyReader { get; } = null!;
    private ITokenIssuer TokenIssuer { get; } = null!;
    private IPasswordHasher PasswordHasher { get; } = null!;
    private IShareLinkWriter Writer { get; } = null!;
    private IShareLinkEventWriter Events { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; }

    public CreateShareLinkUseCase(IClock clock) => Clock = clock;

    public CreateShareLinkUseCase(
        IContentTreeLock treeLock,
        ISpaceAuthorizationReader spaceReader,
        IUserRepository userRepository,
        IFolderReader folderReader,
        IFolderAncestryReader ancestryReader,
        IFileAccessReader fileReader,
        IMalwareScanPolicyReader scanPolicyReader,
        ITokenIssuer tokenIssuer,
        IPasswordHasher passwordHasher,
        IShareLinkWriter writer,
        IShareLinkEventWriter events,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock)
    {
        TreeLock = treeLock;
        SpaceReader = spaceReader;
        UserRepository = userRepository;
        FolderReader = folderReader;
        AncestryReader = ancestryReader;
        FileReader = fileReader;
        ScanPolicyReader = scanPolicyReader;
        TokenIssuer = tokenIssuer;
        PasswordHasher = passwordHasher;
        Writer = writer;
        Events = events;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
    }

    public async Task<Result<CreateShareLinkResultDto>> ExecuteAsync(
        CreateShareLinkCommand input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new CreateShareLinkCommandValidator(Clock).Validate(input);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<CreateShareLinkResultDto>();
        }

        if (TreeLock is null || SpaceReader is null || UserRepository is null || FolderReader is null
            || AncestryReader is null || FileReader is null || ScanPolicyReader is null || TokenIssuer is null
            || PasswordHasher is null || Writer is null || Events is null || UnitOfWork is null
            || TransactionExecutor is null || Clock is null)
        {
            return Result.Fail<CreateShareLinkResultDto>(CommonError.DependencyUnavailable());
        }

        var policy = new ShareLinkPolicy(
            input.Title, input.ExpiresAt, input.AllowPreview, input.AllowDownload, input.MaxDownloadCount);
        var permissionResult = ShareLinkUseCaseSupport.ConfirmPolicyWithinPermissions(input.Mount, policy);
        if (permissionResult.IsFailed)
        {
            return Result.Fail<CreateShareLinkResultDto>(permissionResult.Errors);
        }

        var passwordHash = input.Password is null ? null : PasswordHasher.Hash(input.Password);
        var issued = TokenIssuer.Issue(TokenKind.ShareLink);
        var hashResult = TokenHash.Create(issued.HashedToken);
        if (hashResult.IsFailed)
        {
            return Result.Fail<CreateShareLinkResultDto>(hashResult.Errors);
        }

        return await TransactionExecutor.ExecuteAsync(
            ct => CreateInTransactionAsync(input, policy, passwordHash, hashResult.Value, issued.PlainToken, ct),
            cancellationToken: cancellationToken);
    }

    private async Task<Result<CreateShareLinkResultDto>> CreateInTransactionAsync(
        CreateShareLinkCommand input,
        ShareLinkPolicy policy,
        string? passwordHash,
        TokenHash tokenHash,
        string shareToken,
        CancellationToken cancellationToken)
    {
        var mount = input.Mount;
        var scopeResult = await ContentUseCaseSupport.ConfirmActiveScopeAsync(
            TreeLock!, SpaceReader!, mount, ContentTreeLockMode.Shared, cancellationToken);
        if (scopeResult.IsFailed)
        {
            return Result.Fail<CreateShareLinkResultDto>(scopeResult.Errors);
        }

        var creatorResult = await UserRepository!.FindByIdAsync(mount.Space.UserId, cancellationToken);
        if (creatorResult.IsFailed)
        {
            return Result.Fail<CreateShareLinkResultDto>(creatorResult.Errors);
        }

        if (creatorResult.Value is not { } creator)
        {
            return Result.Fail<CreateShareLinkResultDto>(CommonError.ResourceNotFound());
        }

        var targetResult = input.Target.Type == ShareLinkTargetType.Folder
            ? await ReadFolderTargetAsync(mount, input.Target.PublicId, cancellationToken)
            : await ReadFileTargetAsync(mount, input.Target.PublicId, cancellationToken);
        if (targetResult.IsFailed)
        {
            return Result.Fail<CreateShareLinkResultDto>(targetResult.Errors);
        }

        var now = Clock!.UtcNow;
        var creation = ShareLink.Create(
            mount.Space.SpaceId,
            mount.MountId,
            mount.Space.UserId,
            tokenHash,
            targetResult.Value.Target,
            policy,
            passwordHash,
            now);
        if (creation.IsFailed)
        {
            return ShareLinkUseCaseSupport.TranslateDomainFailure<CreateShareLinkResultDto>(creation.Errors);
        }

        var link = creation.Value;
        var addResult = await Writer!.AddAsync(link, cancellationToken);
        if (addResult.IsFailed)
        {
            return Result.Fail<CreateShareLinkResultDto>(addResult.Errors);
        }

        var eventResult = await Events!.AddAsync(ShareLinkEventKind.ShareLinkCreated, link.PublicId, cancellationToken);
        if (eventResult.IsFailed)
        {
            return Result.Fail<CreateShareLinkResultDto>(eventResult.Errors);
        }

        var saveResult = await UnitOfWork!.SaveChangesAsync(cancellationToken);
        if (saveResult.IsFailed)
        {
            return Result.Fail<CreateShareLinkResultDto>(saveResult.Errors);
        }

        return Result.Ok(new CreateShareLinkResultDto(
            ShareLinkUseCaseSupport.ToDto(link, targetResult.Value.Snapshot, creator.PublicId, creator.DisplayName, now),
            shareToken,
            $"/share/{shareToken}",
            link.Version));
    }

    /// <summary>폴더 대상은 폴더와 그 조상 사슬이 모두 ACTIVE여야 한다. 폴더 링크는 하위 파일의 판정을 보지 않는다.</summary>
    private async Task<Result<ShareLinkTargetRead>> ReadFolderTargetAsync(
        AuthorizedMountContext mount,
        Guid folderPublicId,
        CancellationToken cancellationToken)
    {
        var readResult = await FolderReader!.ReadAsync(mount.MountId, folderPublicId, cancellationToken);
        if (readResult.IsFailed)
        {
            return Result.Fail<ShareLinkTargetRead>(readResult.Errors);
        }

        var visibleResult = FolderUseCaseSupport.RequireVisible(readResult.Value, mount, folderPublicId);
        if (visibleResult.IsFailed)
        {
            return Result.Fail<ShareLinkTargetRead>(visibleResult.Errors);
        }

        var folder = visibleResult.Value.Folder;
        if (folder.Status != ContentLifecycleStatus.Active)
        {
            return Result.Fail<ShareLinkTargetRead>(FolderUseCaseSupport.InvalidStatus());
        }

        var ancestryResult = await FolderUseCaseSupport.ReadActiveAncestryAsync(
            AncestryReader!, mount, folder.Id, cancellationToken);
        if (ancestryResult.IsFailed)
        {
            return Result.Fail<ShareLinkTargetRead>(ancestryResult.Errors);
        }

        return Result.Ok(new ShareLinkTargetRead(
            new ShareLinkTargetSnapshot(folder.PublicId, folder.Name, folder.Status),
            ShareTarget.Folder(mount.Space.SpaceId, mount.MountId, folder.Id)));
    }

    /// <summary>파일 대상은 파일과 그 조상이 ACTIVE이고 FL-03(SHARE)을 통과해야 한다. 요청자는 대상을 볼 수 있으므로 판정 결과를 숨기지 않는다.</summary>
    private async Task<Result<ShareLinkTargetRead>> ReadFileTargetAsync(
        AuthorizedMountContext mount,
        Guid filePublicId,
        CancellationToken cancellationToken)
    {
        var readResult = await FileReader!.FindByPublicIdAsync(mount.MountId, filePublicId, cancellationToken);
        if (readResult.IsFailed)
        {
            return Result.Fail<ShareLinkTargetRead>(readResult.Errors);
        }

        var snapshot = readResult.Value;
        if (snapshot is null
            || snapshot.File.PublicId != filePublicId
            || snapshot.File.MountId != mount.MountId
            || snapshot.File.SpaceId != mount.Space.SpaceId
            || snapshot.File.LifecycleStatus is ContentLifecycleStatus.Purging or ContentLifecycleStatus.Purged)
        {
            return Result.Fail<ShareLinkTargetRead>(CommonError.ResourceNotFound());
        }

        var file = snapshot.File;
        if (file.LifecycleStatus != ContentLifecycleStatus.Active
            || snapshot.Ancestors.Any(ancestor => ancestor.Status != ContentLifecycleStatus.Active))
        {
            return Result.Fail<ShareLinkTargetRead>(FileUseCaseSupport.InvalidStatus());
        }

        var policyResult = await ScanPolicyReader!.ReadAsync(cancellationToken);
        if (policyResult.IsFailed)
        {
            return Result.Fail<ShareLinkTargetRead>(policyResult.Errors);
        }

        var shareResult = file.CanShare(policyResult.Value);
        if (shareResult.IsFailed)
        {
            return Result.Fail<ShareLinkTargetRead>(shareResult.Errors);
        }

        return Result.Ok(new ShareLinkTargetRead(
            new ShareLinkTargetSnapshot(file.PublicId, file.Name, file.LifecycleStatus),
            ShareTarget.File(mount.Space.SpaceId, mount.MountId, file.Id)));
    }

    private readonly record struct ShareLinkTargetRead(
        ShareLinkTargetSnapshot Snapshot,
        ShareTarget Target);
}
