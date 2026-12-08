using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Abstractions.Storage;
using CloudSharp.Core.Common.Tokens;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Tests.UseCases.Files;
using CloudSharp.Core.Tests.UseCases.Folders;
using CloudSharp.Core.UseCases.Downloads;
using CloudSharp.Core.UseCases.Shares.Browsing;
using CloudSharp.Core.UseCases.Shares.DownloadGrants;
using CloudSharp.Core.UseCases.Shares.Verifications;
using CloudSharp.TestSupport.Fakes;
using FluentResults;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Shares.ShareTestData;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Tests.UseCases.Shares;

internal sealed class PublicShareHarness : ITokenHasher, IShareLinkAccessReader, IShareLinkDownloadCounter
{
    public FakeClock Clock { get; } = new(Now);
    public FakePasswordHasher Passwords { get; } = new();
    public FakeTokenIssuer Tokens { get; } = new();
    public RecordingFileAccessReader Files { get; } = new();
    public RecordingFolderReader Folders { get; } = new();
    public RecordingFolderAncestryReader Ancestry { get; } = new();
    public RecordingMalwareScanPolicyReader Scan { get; } = new();
    public RecordingFileAnnotationReader Annotations { get; } = new();
    public RecordingShareDownloadGrantStore Grants { get; } = new();

    public ShareLinkAccessSnapshot? Access { get; private set; }
    public IError? AccessFailure { get; set; }
    public IError? TouchFailure { get; set; }
    public IError? AttemptFailure { get; set; }
    public bool CompletedIncremented { get; set; } = true;
    public List<string> HashedTokens { get; } = [];
    public List<TokenHash> HashReads { get; } = [];
    public List<long> IdReads { get; } = [];
    public List<(long ShareLinkId, DateTimeOffset At)> Touches { get; } = [];
    public List<long> Attempts { get; } = [];
    public List<long> Completions { get; } = [];

    public VerifyShareLinkUseCase Verify => new(this, this, Passwords, this, Scan, Annotations, Clock);

    public BrowseShareLinkUseCase Browse(IActiveContentChildrenReader children) =>
        new(this, this, Passwords, this, Folders, Ancestry, children, Scan, Annotations, Clock);

    public IssueShareDownloadGrantUseCase Issue(IFileStorageObjectChecker storage) =>
        new(this, this, Passwords, this, Files, Scan, Annotations, storage, Grants, Tokens, Clock);

    public ShareGrantStreamPolicy Stream => new(this, Files, Scan, Grants, this, Clock);

    public void SeedLink(
        ShareLink link,
        FolderReadSnapshot? folder = null,
        File? file = null,
        IReadOnlyList<FolderAncestor>? ancestors = null,
        SpaceStatus spaceStatus = SpaceStatus.Active,
        MountStatus mountStatus = MountStatus.Active)
    {
        var target = ReadSnapshot(link).Target;
        if (folder is { Folder: var root })
        {
            target = new ShareLinkTargetSnapshot(root.PublicId, root.Name, root.Status);
        }

        if (file is not null)
        {
            target = new ShareLinkTargetSnapshot(file.PublicId, file.Name, file.LifecycleStatus);
        }

        Access = new ShareLinkAccessSnapshot(link, spaceStatus, mountStatus, target, ancestors ?? [], file);
    }

    public string Hash(string plainToken)
    {
        HashedTokens.Add(plainToken);
        return ShareTokenHash.Value;
    }

    bool ITokenHasher.Verify(string plainToken, string expectedHashedToken) => Hash(plainToken) == expectedHashedToken;

    public Task<Result<ShareLinkAccessSnapshot?>> FindByTokenHashAsync(
        TokenHash tokenHash, CancellationToken cancellationToken = default)
    {
        HashReads.Add(tokenHash);
        return ReadAsync();
    }

    public Task<Result<ShareLinkAccessSnapshot?>> FindByIdAsync(
        long shareLinkId, CancellationToken cancellationToken = default)
    {
        IdReads.Add(shareLinkId);
        return ReadAsync();
    }

    public Task<Result> TouchAccessAsync(
        long shareLinkId, DateTimeOffset accessedAt, CancellationToken cancellationToken = default)
    {
        Touches.Add((shareLinkId, accessedAt));
        return Task.FromResult(TouchFailure is { } failure ? Result.Fail(failure) : Result.Ok());
    }

    public Task<Result> IncrementAttemptAsync(long shareLinkId, CancellationToken cancellationToken = default)
    {
        Attempts.Add(shareLinkId);
        return Task.FromResult(AttemptFailure is { } failure ? Result.Fail(failure) : Result.Ok());
    }

    public Task<Result<bool>> TryIncrementCompletedAsync(long shareLinkId, CancellationToken cancellationToken = default)
    {
        Completions.Add(shareLinkId);
        return Task.FromResult(Result.Ok(CompletedIncremented));
    }

    private Task<Result<ShareLinkAccessSnapshot?>> ReadAsync() =>
        Task.FromResult(AccessFailure is { } failure
            ? Result.Fail<ShareLinkAccessSnapshot?>(failure)
            : Result.Ok(Access));
}
