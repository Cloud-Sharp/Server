using CloudSharp.Core.Abstractions.Auth;
using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Common.Tokens;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.ShareLinks;
using System.Collections.Frozen;
using FluentResults;
using CloudSharp.Core.UseCases.Contents;
using CloudSharp.Core.UseCases.Contents.Listings;
using CloudSharp.Core.UseCases.Files;
using CloudSharp.Core.UseCases.Shares.Dtos;

namespace CloudSharp.Core.UseCases.Shares.Browsing;

public sealed class BrowseShareLinkUseCase : IUseCase<BrowseShareLinkQuery, PublicShareFolderPageDto>
{
    private IShareLinkAccessReader AccessReader { get; } = null!;
    private ITokenHasher TokenHasher { get; } = null!;
    private IPasswordHasher PasswordHasher { get; } = null!;
    private IShareLinkDownloadCounter DownloadCounter { get; } = null!;
    private IFolderReader FolderReader { get; } = null!;
    private IFolderAncestryReader AncestryReader { get; } = null!;
    private IActiveContentChildrenReader ChildrenReader { get; } = null!;
    private IMalwareScanPolicyReader ScanPolicyReader { get; } = null!;
    private IFileAnnotationReader Annotations { get; } = null!;
    private IClock Clock { get; } = null!;

    public BrowseShareLinkUseCase() { }

    public BrowseShareLinkUseCase(
        IShareLinkAccessReader accessReader,
        ITokenHasher tokenHasher,
        IPasswordHasher passwordHasher,
        IShareLinkDownloadCounter downloadCounter,
        IFolderReader folderReader,
        IFolderAncestryReader ancestryReader,
        IActiveContentChildrenReader childrenReader,
        IMalwareScanPolicyReader scanPolicyReader,
        IFileAnnotationReader annotations,
        IClock clock)
    {
        AccessReader = accessReader;
        TokenHasher = tokenHasher;
        PasswordHasher = passwordHasher;
        DownloadCounter = downloadCounter;
        FolderReader = folderReader;
        AncestryReader = ancestryReader;
        ChildrenReader = childrenReader;
        ScanPolicyReader = scanPolicyReader;
        Annotations = annotations;
        Clock = clock;
    }

    public async Task<Result<PublicShareFolderPageDto>> ExecuteAsync(
        BrowseShareLinkQuery input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new BrowseShareLinkQueryValidator().Validate(input);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<PublicShareFolderPageDto>();
        }

        if (AccessReader is null || TokenHasher is null || PasswordHasher is null || DownloadCounter is null
            || FolderReader is null || AncestryReader is null || ChildrenReader is null
            || ScanPolicyReader is null || Annotations is null || Clock is null)
        {
            return Result.Fail<PublicShareFolderPageDto>(CommonError.DependencyUnavailable());
        }

        var now = Clock.UtcNow;
        var resolveResult = await PublicShareAccessSupport.ResolveAsync(
            input.ShareToken, input.Password, AccessReader, TokenHasher, PasswordHasher, now, cancellationToken);
        if (resolveResult.IsFailed)
        {
            return Result.Fail<PublicShareFolderPageDto>(resolveResult.Errors);
        }

        var snapshot = resolveResult.Value;
        var link = snapshot.Link;
        if (link.Target.Type != ShareLinkTargetType.Folder || link.Target.FolderId is not { } rootFolderId)
        {
            return Result.Fail<PublicShareFolderPageDto>(ShareLinkError.NotBrowsable());
        }

        var locationResult = await ResolveLocationAsync(link, rootFolderId, snapshot.Target, input.FolderPublicId, cancellationToken);
        if (locationResult.IsFailed)
        {
            return Result.Fail<PublicShareFolderPageDto>(locationResult.Errors);
        }

        var location = locationResult.Value;
        var pageResult = await ChildrenReader!.ReadActiveAsync(
            link.SpaceId,
            link.MountId,
            location.FolderId,
            input.Cursor,
            input.Limit,
            input.Type,
            input.Sort,
            input.Descending,
            cancellationToken);
        if (pageResult.IsFailed)
        {
            return Result.Fail<PublicShareFolderPageDto>(pageResult.Errors);
        }

        var itemsResult = await ProjectAsync(pageResult.Value.Items, link, cancellationToken);
        if (itemsResult.IsFailed)
        {
            return Result.Fail<PublicShareFolderPageDto>(itemsResult.Errors);
        }

        await PublicShareAccessSupport.TouchAccessAsync(DownloadCounter, link.Id, now, cancellationToken);
        return Result.Ok(new PublicShareFolderPageDto(
            location.Folder, location.Ancestors, itemsResult.Value, pageResult.Value.NextCursor));
    }

    /// <summary>
    /// 요청한 위치가 공유 root 안에 있는지 조상 사슬로 확인한다. root 밖의 폴더, 다른 Mount의 폴더, 없는 폴더,
    /// ACTIVE가 아닌 폴더를 구분하지 않는다. 위치 표시는 root부터 지금 위치의 부모까지다.
    /// </summary>
    private async Task<Result<ShareLocation>> ResolveLocationAsync(
        ShareLink link,
        long rootFolderId,
        ShareLinkTargetSnapshot root,
        Guid? folderPublicId,
        CancellationToken cancellationToken)
    {
        if (folderPublicId is not { } requestedPublicId)
        {
            return Result.Ok(new ShareLocation(new PublicShareLocationDto(root.PublicId, root.Name), [], rootFolderId));
        }

        var readResult = await FolderReader!.ReadAsync(link.MountId, requestedPublicId, cancellationToken);
        if (readResult.IsFailed)
        {
            return Result.Fail<ShareLocation>(readResult.Errors);
        }

        var folder = readResult.Value?.Folder;
        if (folder is null
            || folder.PublicId != requestedPublicId
            || folder.MountId != link.MountId
            || folder.SpaceId != link.SpaceId
            || folder.Status != ContentLifecycleStatus.Active)
        {
            return Result.Fail<ShareLocation>(ShareLinkError.ItemNotFound());
        }

        var chainResult = await AncestryReader!.ReadAsync(link.MountId, folder.Id, cancellationToken);
        if (chainResult.IsFailed)
        {
            return Result.Fail<ShareLocation>(chainResult.Errors);
        }

        var chain = chainResult.Value;
        var rootIndex = chain.ToList().FindIndex(ancestor => ancestor.Id == rootFolderId);
        if (chain.Count == 0 || chain[0].Id != folder.Id || rootIndex < 0
            || chain.Any(ancestor => ancestor.Status != ContentLifecycleStatus.Active))
        {
            return Result.Fail<ShareLocation>(ShareLinkError.ItemNotFound());
        }

        var ancestors = chain.Skip(1).Take(rootIndex).Reverse()
            .Select(ancestor => new PublicShareLocationDto(ancestor.PublicId, ancestor.Name))
            .ToArray();
        return Result.Ok(new ShareLocation(
            new PublicShareLocationDto(folder.PublicId, folder.Name), ancestors, folder.Id));
    }

    /// <summary>페이지의 ACTIVE 항목을 공개 필드로 바꾼다. 파일 가용 값은 페이지의 파일에 대해 스캔 설정과 분석 결과를 한 번씩 읽어 계산한다.</summary>
    private async Task<Result<IReadOnlyList<PublicShareEntryDto>>> ProjectAsync(
        IReadOnlyList<ContentEntryReadSnapshot> entries,
        ShareLink link,
        CancellationToken cancellationToken)
    {
        var fileIds = entries.OfType<FileEntryReadSnapshot>().Select(file => file.Id).Distinct().ToArray();
        var scanPolicy = MalwareScanPolicy.Default;
        IReadOnlyDictionary<long, FileAnnotationSnapshot> annotations = FrozenDictionary<long, FileAnnotationSnapshot>.Empty;
        if (fileIds.Length > 0)
        {
            var policyResult = await ScanPolicyReader!.ReadAsync(cancellationToken);
            if (policyResult.IsFailed)
            {
                return Result.Fail<IReadOnlyList<PublicShareEntryDto>>(policyResult.Errors);
            }

            var annotationsResult = await Annotations!.ReadAsync(fileIds, cancellationToken);
            if (annotationsResult.IsFailed)
            {
                return Result.Fail<IReadOnlyList<PublicShareEntryDto>>(annotationsResult.Errors);
            }

            scanPolicy = policyResult.Value;
            annotations = annotationsResult.Value;
        }

        var items = new PublicShareEntryDto[entries.Count];
        for (var index = 0; index < entries.Count; index++)
        {
            items[index] = entries[index] switch
            {
                FolderEntryReadSnapshot folder => new PublicShareFolderEntryDto(
                    folder.PublicId, folder.Name, folder.UpdatedAt),
                FileEntryReadSnapshot file => PublicShareAccessSupport.ToFileEntry(
                    file, link, scanPolicy, FileUseCaseSupport.GetAnnotationsOrEmpty(annotations, file.Id)),
                _ => throw new InvalidOperationException(
                    $"Unsupported content entry snapshot type: {entries[index].GetType().FullName}."),
            };
        }

        return Result.Ok<IReadOnlyList<PublicShareEntryDto>>(items);
    }

    private readonly record struct ShareLocation(
        PublicShareLocationDto Folder,
        IReadOnlyList<PublicShareLocationDto> Ancestors,
        long FolderId);
}
