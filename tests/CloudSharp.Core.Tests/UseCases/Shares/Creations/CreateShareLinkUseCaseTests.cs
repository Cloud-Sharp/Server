using CloudSharp.Core.Domain.ShareLinks.Event;
using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Tokens;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Tests.UseCases.Files;
using CloudSharp.Core.UseCases.Shares.Creations;
using CloudSharp.Core.UseCases.Shares.Dtos;
using CloudSharp.TestSupport.Fakes;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Files.FileTestData;
using static CloudSharp.Core.Tests.UseCases.Shares.ShareTestData;
using FolderData = CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;
using TargetInput = CloudSharp.Core.UseCases.Shares.ShareLinkTarget;

namespace CloudSharp.Core.Tests.UseCases.Shares.Creations;

[TestFixture]
public sealed class CreateShareLinkUseCaseTests
{
    [TestCase(ShareLinkTargetType.Folder)]
    [TestCase(ShareLinkTargetType.File)]
    public async Task ExecuteAsync_ShouldPersistActiveLinkAndReturnOneTimeSecret(ShareLinkTargetType type)
    {
        // Arrange
        var harness = new ShareWriteHarness();
        var folder = FolderData.Snapshot(101);
        harness.SeedFolders(folder);
        var file = StoredFile(parent: folder, scanStatus: FileScanStatus.Malicious).File;
        harness.Files.Snapshot = new(file, FolderData.AncestorChain(folder, []), SpaceStatus.Active, MountStatus.Active);
        harness.Scan.Policy = new(true, MalwareResponseLevel.Warn);
        var targetPublicId = type == ShareLinkTargetType.File ? file.PublicId : folder.Folder.PublicId;
        var targetName = type == ShareLinkTargetType.File ? file.Name : folder.Folder.Name;
        var command = new CreateShareLinkCommand(
            harness.Context, new(type, targetPublicId), "  Review  ", Now.AddDays(1), Password,
            AllowPreview: false, MaxDownloadCount: 5);

        // Act
        var result = await harness.Create.ExecuteAsync(command);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        var saved = harness.Store.Adds.Single();
        var issued = harness.TokenIssuer.IssuedTokens.Single();
        var creator = User(harness.Context.Space.UserId);
        Assert.That(harness.Locks, Is.EqualTo(new[] { (harness.Context.MountId, ContentTreeLockMode.Shared) }));
        Assert.That(harness.PasswordHasher.HashedInputs, Is.EqualTo(new[] { Password }));
        Assert.That(saved.TokenHash.Value, Is.EqualTo(issued.HashedToken));
        Assert.That(saved.PasswordHash, Is.EqualTo(new FakePasswordHasher().Hash(Password)));
        Assert.That(saved.CreatedByUserId, Is.EqualTo(harness.Context.Space.UserId));
        Assert.That(saved.Target.Type, Is.EqualTo(type));
        Assert.That(saved.Target.FileId ?? saved.Target.FolderId, Is.EqualTo(
            type == ShareLinkTargetType.File ? file.Id : folder.Folder.Id));
        Assert.That(saved.Policy, Is.EqualTo(new ShareLinkPolicy(
            "Review", Now.AddDays(1), AllowPreview: false, AllowDownload: true, MaxDownloadCount: 5)));
        Assert.That(saved.Status, Is.EqualTo(ShareLinkStatus.Active));
        Assert.That(saved.Version, Is.EqualTo(1));
        Assert.That(saved.DownloadCompletedCount, Is.Zero);
        Assert.That(result.Value.ShareLink, Is.EqualTo(new ShareLinkDto(
            saved.PublicId,
            "Review",
            new ShareLinkTargetDto(type, targetPublicId, targetName, ContentLifecycleStatus.Active),
            ShareLinkStatus.Active,
            true,
            false,
            true,
            Now.AddDays(1),
            5,
            0,
            new ShareLinkCreatorDto(creator.PublicId, creator.DisplayName),
            null,
            Now,
            Now)));
        Assert.That(result.Value.ShareToken, Does.StartWith(TokenPrefixes.Get(TokenKind.ShareLink)));
        Assert.That(result.Value.ShareToken, Is.EqualTo(issued.PlainToken));
        Assert.That(result.Value.ShareUrl, Is.EqualTo($"/share/{issued.PlainToken}"));
        Assert.That(result.Value.Version, Is.EqualTo(saved.Version));
        Assert.That(harness.Store.Events, Is.EqualTo(new[] { (typeof(ShareLinkCreated), saved.PublicId) }));
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (1, 0, 1) }));
        harness.AssertCommitted();
    }

    [Test]
    public async Task ExecuteAsync_ShouldHashPasswordAndIssueTokenOutsideTransaction()
    {
        // Arrange
        var harness = new ShareWriteHarness();
        harness.SeedFolders(FolderData.Snapshot(101));
        var command = FolderCommand(harness) with { Password = Password };

        // Act
        var result = await harness.Create.ExecuteAsync(command);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(harness.PasswordHasher.HashedInTransaction, Is.EqualTo(new[] { false }));
        Assert.That(harness.TokenIssuer.IssuedInTransaction, Is.EqualTo(new[] { false }));
    }

    [Test]
    public async Task ExecuteAsync_ShouldCreateLinkWithinRestrictedPermissions()
    {
        // Arrange
        var harness = new ShareWriteHarness(canDownload: false);
        harness.SeedFolders(FolderData.Snapshot(101));
        var command = FolderCommand(harness) with { AllowDownload = false };

        // Act
        var result = await harness.Create.ExecuteAsync(command);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        var saved = harness.Store.Adds.Single();
        Assert.That(saved.AllowDownload, Is.False);
        Assert.That(saved.AllowPreview, Is.False);
        harness.AssertCommitted();
    }

    [TestCase(false, true)]
    [TestCase(true, false)]
    public async Task ExecuteAsync_ShouldRejectPolicyAbovePermissionsBeforeOpeningTransaction(
        bool allowPreview, bool allowDownload)
    {
        // Arrange
        var harness = new ShareWriteHarness(canDownload: false);
        var command = FolderCommand(harness) with { AllowPreview = allowPreview, AllowDownload = allowDownload };

        // Act
        var result = await harness.Create.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Auth.SpacePermissionDenied);
        Assert.That(harness.Locks, Is.Empty);
        Assert.That(harness.Folders.Reads, Is.Empty);
        Assert.That(harness.TokenIssuer.IssuedTokens, Is.Empty);
        Assert.That(harness.Transaction.CommitCount, Is.Zero);
        Assert.That(harness.Transaction.RollbackCount, Is.Zero);
        harness.AssertNoWrites();
    }

    [TestCase(SpaceStatus.Archived, MountStatus.Active, ErrorCodes.Space.Archived)]
    [TestCase(SpaceStatus.Active, MountStatus.Archived, ErrorCodes.Mount.Archived)]
    public async Task ExecuteAsync_ShouldRejectLatestArchivedScope(
        SpaceStatus latestSpaceStatus, MountStatus latestMountStatus, string errorCode)
    {
        // Arrange
        var harness = new ShareWriteHarness(latestSpaceStatus) { LatestMountStatus = latestMountStatus };

        // Act
        var result = await harness.Create.ExecuteAsync(FolderCommand(harness));

        // Assert
        AssertError(result, errorCode);
        Assert.That(harness.Locks, Is.EqualTo(new[] { (harness.Context.MountId, ContentTreeLockMode.Shared) }));
        Assert.That(harness.Folders.Reads, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCaseSource(nameof(UnavailableFolderTargets))]
    public async Task ExecuteAsync_ShouldRejectUnavailableFolderTarget(FolderReadSnapshot[] chain, string errorCode)
    {
        // Arrange
        var harness = new ShareWriteHarness();
        harness.SeedFolders(chain);

        // Act
        var result = await harness.Create.ExecuteAsync(FolderCommand(harness));

        // Assert
        AssertError(result, errorCode);
        Assert.That(harness.Folders.Reads, Is.EqualTo(new[] { (harness.Context.MountId, SharedFolderPublicId) }));
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(TestName = "FL-03-01 {m}")]
    public async Task ExecuteAsync_ShouldReadOneFileSnapshotWithinAuthorizedMount()
    {
        var harness = new ShareWriteHarness();
        var parent = FolderData.Snapshot(101);
        var file = StoredFile(parent: parent, scanStatus: FileScanStatus.Passed).File;
        harness.Files.Snapshot = new(file, FolderData.AncestorChain(parent, []), SpaceStatus.Active, MountStatus.Active);
        var command = new CreateShareLinkCommand(
            harness.Context, new(ShareLinkTargetType.File, file.PublicId), AllowPreview: false);

        var result = await harness.Create.ExecuteAsync(command);

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(harness.Store.Adds.Single().Target.FileId, Is.EqualTo(file.Id));
        Assert.That(harness.Files.PublicReads, Is.EqualTo(new[] { (harness.Context.MountId, file.PublicId) }));
        Assert.That(harness.Files.InternalReads, Is.Empty);
        Assert.That(harness.Folders.Reads, Is.Empty);
        Assert.That(harness.Ancestry.Reads, Is.Empty);
        Assert.That(harness.Scan.ReadCount, Is.EqualTo(1));
    }

    [TestCase(SpaceId + 1, FolderData.MountId, 801, TestName = "FL-03-04 {m}(other space)")]
    [TestCase(SpaceId, FolderData.MountId + 1, 801, TestName = "FL-03-04 {m}(other mount)")]
    [TestCase(SpaceId, FolderData.MountId, 802, TestName = "FL-03-04 {m}(other file)")]
    public async Task ExecuteAsync_ShouldRejectMismatchedFileBeforeReadingScanPolicy(long spaceId, long mountId, long id)
    {
        var harness = new ShareWriteHarness();
        var file = AdminFileTestData.StoredFile(id: id, spaceId: spaceId, mountId: mountId, scanStatus: FileScanStatus.Passed).File;
        harness.Files.Snapshot = new(file, [], SpaceStatus.Active, MountStatus.Active);
        var command = new CreateShareLinkCommand(
            harness.Context, new(ShareLinkTargetType.File, SharedFilePublicId), AllowPreview: false);

        var result = await harness.Create.ExecuteAsync(command);

        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(harness.Scan.ReadCount, Is.Zero);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(SpaceStatus.Deleting, TestName = "FL-03-06 {m}{a}")]
    [TestCase(SpaceStatus.Deleted, TestName = "FL-03-06 {m}{a}")]
    public async Task ExecuteAsync_ShouldRejectUnavailableSpaceInLatestFileSnapshot(SpaceStatus status)
    {
        var harness = new ShareWriteHarness();
        harness.Files.Snapshot = new(StoredFile().File, [], status, MountStatus.Active);
        var command = new CreateShareLinkCommand(
            harness.Context, new(ShareLinkTargetType.File, SharedFilePublicId), AllowPreview: false);

        var result = await harness.Create.ExecuteAsync(command);

        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(harness.Scan.ReadCount, Is.Zero);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(ContentLifecycleStatus.Active, MalwareResponseLevel.Restrict, ErrorCodes.File.MalwareRestricted)]
    [TestCase(ContentLifecycleStatus.Active, MalwareResponseLevel.Quarantine, ErrorCodes.File.Quarantined)]
    [TestCase(ContentLifecycleStatus.Trashed, MalwareResponseLevel.Warn, ErrorCodes.File.InvalidStatus)]
    [TestCase(ContentLifecycleStatus.Purging, MalwareResponseLevel.Warn, ErrorCodes.Common.ResourceNotFound)]
    [TestCase(ContentLifecycleStatus.Purged, MalwareResponseLevel.Warn, ErrorCodes.Common.ResourceNotFound)]
    public async Task ExecuteAsync_ShouldRejectUnavailableFileTarget(
        ContentLifecycleStatus status, MalwareResponseLevel response, string errorCode)
    {
        // Arrange
        var harness = new ShareWriteHarness();
        var file = StoredFile(status: status, scanStatus: FileScanStatus.Malicious).File;
        harness.Files.Snapshot = new(file, [], SpaceStatus.Active, MountStatus.Active);
        harness.Scan.Policy = new(true, response);
        var command = new CreateShareLinkCommand(
            harness.Context, new(ShareLinkTargetType.File, file.PublicId), AllowPreview: false);

        // Act
        var result = await harness.Create.ExecuteAsync(command);

        // Assert
        AssertError(result, errorCode);
        Assert.That(harness.Files.PublicReads, Is.EqualTo(new[] { (harness.Context.MountId, file.PublicId) }));
        Assert.That(harness.Scan.ReadCount, Is.EqualTo(status == ContentLifecycleStatus.Active ? 1 : 0));
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectMissingFileTarget()
    {
        // Arrange
        var harness = new ShareWriteHarness();
        var command = new CreateShareLinkCommand(
            harness.Context, new(ShareLinkTargetType.File, SharedFilePublicId), AllowPreview: false);

        // Act
        var result = await harness.Create.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(harness.Files.PublicReads, Is.EqualTo(new[] { (harness.Context.MountId, SharedFilePublicId) }));
        Assert.That(harness.Scan.ReadCount, Is.Zero);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectFileUnderInactiveAncestor()
    {
        // Arrange
        var harness = new ShareWriteHarness();
        var parent = FolderData.Snapshot(101, status: ContentLifecycleStatus.Trashing);
        var file = StoredFile(parent: parent).File;
        harness.Files.Snapshot = new(file, FolderData.AncestorChain(parent, []), SpaceStatus.Active, MountStatus.Active);
        var command = new CreateShareLinkCommand(
            harness.Context, new(ShareLinkTargetType.File, file.PublicId), AllowPreview: false);

        // Act
        var result = await harness.Create.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.File.InvalidStatus);
        Assert.That(harness.Scan.ReadCount, Is.Zero);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRollbackWhenOutboxSaveFails()
    {
        // Arrange
        var harness = new ShareWriteHarness();
        harness.SeedFolders(FolderData.Snapshot(101));
        harness.UnitOfWork.SaveChangesFailureFactory = _ => CommonError.DependencyUnavailable();

        // Act
        var result = await harness.Create.ExecuteAsync(FolderCommand(harness));

        // Assert
        AssertError(result, ErrorCodes.Common.DependencyUnavailable);
        Assert.That(harness.Store.Adds, Has.Count.EqualTo(1));
        Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.EqualTo(1));
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectElapsedExpiryBeforeHashing()
    {
        // Arrange
        var harness = new ShareWriteHarness();
        var command = FolderCommand(harness) with { ExpiresAt = Now, Password = Password };

        // Act
        var result = await harness.Create.ExecuteAsync(command);

        // Assert
        AssertValidationError(result, ErrorCodes.ShareLink.ExpiresAtInvalid, nameof(CreateShareLinkCommand.ExpiresAt));
        Assert.That(harness.PasswordHasher.HashedInputs, Is.Empty);
        Assert.That(harness.Locks, Is.Empty);
        harness.AssertNoWrites();
    }

    [TestCaseSource(nameof(InvalidInputs))]
    public async Task ExecuteAsync_ShouldRejectInvalidInputBeforeOpeningTransaction(
        Func<CreateShareLinkCommand, CreateShareLinkCommand> change, string errorCode, string property)
    {
        // Arrange
        var harness = new ShareWriteHarness();
        var command = change(FolderCommand(harness));

        // Act
        var result = await harness.Create.ExecuteAsync(command);

        // Assert
        AssertValidationError(result, errorCode, property);
        Assert.That(harness.PasswordHasher.HashedInputs, Is.Empty);
        Assert.That(harness.TokenIssuer.IssuedTokens, Is.Empty);
        Assert.That(harness.Locks, Is.Empty);
        harness.AssertNoWrites();
    }

    private static IEnumerable<TestCaseData> UnavailableFolderTargets()
    {
        yield return new TestCaseData(Array.Empty<FolderReadSnapshot>(), ErrorCodes.Common.ResourceNotFound)
            .SetName("{m}(folder target is missing)");
        yield return new TestCaseData(
                new[] { FolderData.Snapshot(101, status: ContentLifecycleStatus.Purging) },
                ErrorCodes.Common.ResourceNotFound)
            .SetName("{m}(folder target is being purged)");
        yield return new TestCaseData(
                new[] { FolderData.Snapshot(101, status: ContentLifecycleStatus.Trashed) },
                ErrorCodes.Folder.InvalidStatus)
            .SetName("{m}(folder target is in the trash)");
        yield return new TestCaseData(
                new[] { FolderData.Snapshot(101, status: ContentLifecycleStatus.Trashing) },
                ErrorCodes.Folder.InvalidStatus)
            .SetName("{m}(folder target is being trashed)");
        var trashingParent = FolderData.Snapshot(100, status: ContentLifecycleStatus.Trashing);
        yield return new TestCaseData(
                new[] { trashingParent, FolderData.Snapshot(101, parent: trashingParent) },
                ErrorCodes.Folder.InvalidStatus)
            .SetName("{m}(folder target ancestor is being trashed)");
    }

    private static IEnumerable<TestCaseData> InvalidInputs()
    {
        yield return Invalid(command => command with { Title = "   " },
            ErrorCodes.ShareLink.TitleInvalid, nameof(CreateShareLinkCommand.Title), "title is blank");
        yield return Invalid(command => command with { Title = new string('t', 256) },
            ErrorCodes.ShareLink.TitleInvalid, nameof(CreateShareLinkCommand.Title), "title exceeds 255 characters");
        yield return Invalid(command => command with { Password = "1234567" },
            ErrorCodes.User.PasswordInvalid, nameof(CreateShareLinkCommand.Password), "password is shorter than 8 characters");
        yield return Invalid(command => command with { Password = new string('p', 129) },
            ErrorCodes.User.PasswordInvalid, nameof(CreateShareLinkCommand.Password), "password exceeds 128 characters");
        yield return Invalid(command => command with { Password = new string(' ', 8) },
            ErrorCodes.User.PasswordInvalid, nameof(CreateShareLinkCommand.Password), "password is whitespace only");
        yield return Invalid(command => command with { MaxDownloadCount = 0 },
            ErrorCodes.ShareLink.MaxDownloadCountInvalid, nameof(CreateShareLinkCommand.MaxDownloadCount),
            "download limit is zero");
        yield return Invalid(command => command with { Target = new TargetInput((ShareLinkTargetType)99, SharedFolderPublicId) },
            ErrorCodes.ShareLink.TargetTypeInvalid, "Target.Type", "target type is undefined");
        yield return Invalid(command => command with { Target = new TargetInput(ShareLinkTargetType.Folder, Guid.Empty) },
            ErrorCodes.Content.InvalidReference, "Target.PublicId", "target public ID is empty");
    }

    private static TestCaseData Invalid(
        Func<CreateShareLinkCommand, CreateShareLinkCommand> change, string errorCode, string property, string name) =>
        new TestCaseData(change, errorCode, property).SetName($"{{m}}({name})");

    private static CreateShareLinkCommand FolderCommand(ShareWriteHarness harness) =>
        new(harness.Context, new(ShareLinkTargetType.Folder, SharedFolderPublicId), AllowPreview: false);
}
