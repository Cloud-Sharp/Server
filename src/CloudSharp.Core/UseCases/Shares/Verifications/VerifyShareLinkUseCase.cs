using CloudSharp.Core.Abstractions.Auth;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Common.Tokens;
using CloudSharp.Core.Domain.ShareLinks;
using FluentResults;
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

    public VerifyShareLinkUseCase(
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

    public async Task<Result<PublicShareDto>> ExecuteAsync(
        VerifyShareLinkQuery input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new VerifyShareLinkQueryValidator().Validate(input);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<PublicShareDto>();
        }

        if (AccessReader is null || TokenHasher is null || PasswordHasher is null || DownloadCounter is null
            || ScanPolicyReader is null || Annotations is null || Clock is null)
        {
            return Result.Fail<PublicShareDto>(CommonError.DependencyUnavailable());
        }

        var now = Clock.UtcNow;
        var resolveResult = await PublicShareAccessSupport.ResolveAsync(
            input.ShareToken, input.Password, AccessReader, TokenHasher, PasswordHasher, now, cancellationToken);
        if (resolveResult.IsFailed)
        {
            return Result.Fail<PublicShareDto>(resolveResult.Errors);
        }

        var snapshot = resolveResult.Value;
        var link = snapshot.Link;
        PublicShareFileEntryDto? file = null;
        if (link.Target.Type == ShareLinkTargetType.File)
        {
            if (snapshot.File is not { } targetFile)
            {
                return Result.Fail<PublicShareDto>(ShareLinkError.NotFound());
            }

            var entryResult = await PublicShareAccessSupport.ReadFileEntryAsync(
                targetFile, link, ScanPolicyReader, Annotations, cancellationToken);
            if (entryResult.IsFailed)
            {
                return Result.Fail<PublicShareDto>(entryResult.Errors);
            }

            file = entryResult.Value;
        }

        await PublicShareAccessSupport.TouchAccessAsync(DownloadCounter, link.Id, now, cancellationToken);
        return Result.Ok(new PublicShareDto(
            link.Target.Type,
            snapshot.Target.Name,
            link.PasswordHash is not null,
            link.AllowPreview,
            link.AllowDownload,
            link.ExpiresAt,
            file));
    }
}
