using CloudSharp.Core.Abstractions.Auth;
using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Abstractions.Storage;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Common.Tokens;
using FluentResults;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Shares.Dtos;

namespace CloudSharp.Core.UseCases.Shares.DownloadGrants;

public sealed class IssueShareDownloadGrantUseCase : IUseCase<IssueShareDownloadGrantCommand, ShareDownloadGrantDto>
{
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

    internal IssueShareDownloadGrantUseCase(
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

    public Task<Result<ShareDownloadGrantDto>> ExecuteAsync(
        IssueShareDownloadGrantCommand input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new IssueShareDownloadGrantCommandValidator().Validate(input);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<ShareDownloadGrantDto>());
        }

        throw new NotImplementedException();
    }
}
