using CloudSharp.Core.Abstractions.Auth;
using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Common.Tokens;
using FluentResults;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Shares.Dtos;

namespace CloudSharp.Core.UseCases.Shares.Verifications;

public sealed class VerifyShareLinkUseCase : IUseCase<VerifyShareLinkQuery, PublicShareDto>
{
    private IShareLinkAccessReader AccessReader { get; } = null!;
    private ITokenHasher TokenHasher { get; } = null!;
    private IPasswordHasher PasswordHasher { get; } = null!;
    private IShareLinkDownloadCounter DownloadCounter { get; } = null!;
    private IMalwareScanPolicyReader ScanPolicyReader { get; } = null!;
    private IFileAnnotationReader Annotations { get; } = null!;
    private IClock Clock { get; } = null!;

    public VerifyShareLinkUseCase() { }

    internal VerifyShareLinkUseCase(
        IShareLinkAccessReader accessReader,
        ITokenHasher tokenHasher,
        IPasswordHasher passwordHasher,
        IShareLinkDownloadCounter downloadCounter,
        IMalwareScanPolicyReader scanPolicyReader,
        IFileAnnotationReader annotations,
        IClock clock)
    {
        AccessReader = accessReader;
        TokenHasher = tokenHasher;
        PasswordHasher = passwordHasher;
        DownloadCounter = downloadCounter;
        ScanPolicyReader = scanPolicyReader;
        Annotations = annotations;
        Clock = clock;
    }

    public Task<Result<PublicShareDto>> ExecuteAsync(
        VerifyShareLinkQuery input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new VerifyShareLinkQueryValidator().Validate(input);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<PublicShareDto>());
        }

        throw new NotImplementedException();
    }
}
