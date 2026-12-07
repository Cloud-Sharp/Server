using CloudSharp.Core.Abstractions.Auth;
using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Common.Tokens;
using FluentResults;
using CloudSharp.Core.Common.Results;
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

    internal BrowseShareLinkUseCase(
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

    public Task<Result<PublicShareFolderPageDto>> ExecuteAsync(
        BrowseShareLinkQuery input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new BrowseShareLinkQueryValidator().Validate(input);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<PublicShareFolderPageDto>());
        }

        throw new NotImplementedException();
    }
}
