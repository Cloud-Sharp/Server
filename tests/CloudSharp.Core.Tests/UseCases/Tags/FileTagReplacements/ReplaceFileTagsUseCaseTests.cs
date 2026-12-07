using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Memberships;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.Tests.UseCases.Files;
using CloudSharp.Core.Tests.UseCases.Folders;
using CloudSharp.Core.UseCases.Tags.FileTagReplacements;
using CloudSharp.TestSupport.Fakes;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Files.FileTestData;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;
using static CloudSharp.Core.Tests.UseCases.Tags.TagTestData;
using ContentFile = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Tests.UseCases.Tags.FileTagReplacements;

[TestFixture]
public class ReplaceFileTagsUseCaseTests
{
    [Test]
    public async Task ExecuteAsync_ShouldSaveOnlyChangedLinksAndReturnOrderedTagsWithNewFileVersion()
    {
        // Arrange
        var harness = new Harness();
        var stored = StoredFile(scanStatus: FileScanStatus.Malicious);
        var file = stored.File;
        harness.FileReader.Seed(stored);
        var kept = StoredTag(name: "Zebra", autoTagKey: "magika:document");
        var removed = StoredTag(TagId + 1, name: "Old");
        var added = StoredTag(TagId + 2, name: "Alpha");
        harness.Tags.Seed(kept, removed, added);
        var automaticLink = Link(1, file, kept, createdByUserId: null);
        var removedLink = Link(2, file, removed, createdByUserId: SpaceOwnerUserId);
        harness.Links.Seed(automaticLink, removedLink);
        harness.SeedAnnotations(file.Id, kept, added);
        var command = new ReplaceFileTagsCommand(harness.Context, file.PublicId, file.Version, [kept.PublicId, added.PublicId]);

        // Act
        var result = await harness.UseCase.ExecuteAsync(command);

        // Assert
        Assert.That(harness.Context.EffectivePermissions, Does.Not.Contain(SpacePermission.FilesWrite));
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(harness.Locks.Single(), Is.EqualTo((command.Mount.MountId, ContentTreeLockMode.Shared, 0, 0)));
        Assert.That(harness.SpaceReader.Reads.Single(), Is.EqualTo((command.Mount.Space.SpacePublicId, command.Mount.Space.UserId)));
        Assert.That(harness.FileReader.Reads.Single(), Is.EqualTo((command.Mount.MountId, command.FilePublicId)));
        var tagRead = harness.Tags.SharedReads.Single();
        Assert.That(tagRead.SpaceId, Is.EqualTo(command.Mount.Space.SpaceId));
        Assert.That(tagRead.PublicIds, Is.EquivalentTo(command.TagPublicIds));
        Assert.That(harness.Links.Reads.Single(), Is.EqualTo(file.Id));

        var removedWrite = harness.Links.Updates.Single();
        Assert.That(removedWrite.Id, Is.EqualTo(removedLink.Id));
        Assert.That(removedWrite.TagId, Is.EqualTo(removed.Id));
        Assert.That(removedWrite.DeletedAt, Is.EqualTo(Now));
        Assert.That(removedWrite.CreatedByUserId, Is.EqualTo(removedLink.CreatedByUserId));
        Assert.That(removedWrite.CreatedAt, Is.EqualTo(removedLink.CreatedAt));
        var addedWrite = harness.Links.Adds.Single();
        Assert.That(addedWrite.FileId, Is.EqualTo(file.Id));
        Assert.That(addedWrite.TagId, Is.EqualTo(added.Id));
        Assert.That(addedWrite.CreatedByUserId, Is.EqualTo(command.Mount.Space.UserId));
        Assert.That(addedWrite.CreatedAt, Is.EqualTo(Now));
        Assert.That(addedWrite.DeletedAt, Is.Null);

        var (updated, expectedVersion) = harness.FileUpdates.Single();
        Assert.That(expectedVersion, Is.EqualTo(file.Version));
        Assert.That(updated.PublicId, Is.EqualTo(file.PublicId));
        Assert.That(updated.Version, Is.EqualTo(file.Version + 1));
        Assert.That(updated.UpdatedAt, Is.EqualTo(Now));
        Assert.That(updated.ScanStatus, Is.EqualTo(FileScanStatus.Malicious));
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (1, 1, 1) }));
        Assert.That(harness.Annotations.Reads.Single(), Is.EqualTo(new[] { file.Id }));
        Assert.That(result.Value.FilePublicId, Is.EqualTo(file.PublicId));
        Assert.That(result.Value.Version, Is.EqualTo(updated.Version));
        Assert.That(result.Value.Tags, Is.EqualTo(new[] { FileTagDtoFor(added), FileTagDtoFor(kept) }));
        harness.AssertCommitted();
    }

    [Test]
    public async Task ExecuteAsync_ShouldClearManualAndAutomaticTags()
    {
        // Arrange
        var harness = new Harness();
        var stored = StoredFile();
        var file = stored.File;
        harness.FileReader.Seed(stored);
        var manual = StoredTag();
        var automatic = StoredTag(TagId + 1, name: "Document", autoTagKey: "magika:document", createdByUserId: null);
        harness.Tags.Seed(manual, automatic);
        harness.Links.Seed(Link(1, file, manual), Link(2, file, automatic, createdByUserId: null));
        var command = new ReplaceFileTagsCommand(harness.Context, file.PublicId, file.Version, []);

        // Act
        var result = await harness.UseCase.ExecuteAsync(command);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.Tags, Is.Empty);
        Assert.That(result.Value.Version, Is.EqualTo(file.Version + 1));
        Assert.That(harness.Links.Adds, Is.Empty);
        Assert.That(harness.Links.Updates.Select(link => (link.TagId, link.DeletedAt)), Is.EquivalentTo(
            new[] { (manual.Id, (DateTimeOffset?)Now), (automatic.Id, (DateTimeOffset?)Now) }));
        Assert.That(harness.FileUpdates.Single().ExpectedVersion, Is.EqualTo(file.Version));
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (1, 0, 2) }));
        harness.AssertCommitted();
    }

    [Test]
    public async Task ExecuteAsync_ShouldAcceptTwentyUniqueTagsAndAdvanceFileVersionOnce()
    {
        // Arrange
        var harness = new Harness();
        var stored = StoredFile();
        var file = stored.File;
        var tags = Enumerable.Range(0, 20)
            .Select(i => StoredTag(TagId + i, name: $"Tag {i:D2}"))
            .ToArray();
        harness.FileReader.Seed(stored);
        harness.Tags.Seed(tags);
        harness.SeedAnnotations(file.Id, tags);
        var command = new ReplaceFileTagsCommand(harness.Context, file.PublicId, file.Version,
            tags.Select(tag => tag.PublicId).ToArray());

        // Act
        var result = await harness.UseCase.ExecuteAsync(command);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.Version, Is.EqualTo(file.Version + 1));
        Assert.That(result.Value.Tags, Is.EqualTo(tags.Select(FileTagDtoFor)));
        Assert.That(harness.Links.Adds.Select(link => link.TagId), Is.EquivalentTo(tags.Select(tag => tag.Id)));
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (1, 20, 0) }));
        harness.AssertCommitted();
    }

    [Test]
    public async Task ExecuteAsync_ShouldReturnCurrentVersionWithoutSavingSameTagSet()
    {
        // Arrange
        var harness = new Harness();
        var stored = StoredFile();
        var file = stored.File;
        harness.FileReader.Seed(stored);
        var alpha = StoredTag(name: "Alpha");
        var zebra = StoredTag(TagId + 1, name: "Zebra");
        harness.Tags.Seed(alpha, zebra);
        harness.Links.Seed(Link(1, file, alpha), Link(2, file, zebra));
        harness.SeedAnnotations(file.Id, zebra, alpha);
        var command = new ReplaceFileTagsCommand(harness.Context, file.PublicId, file.Version, [zebra.PublicId, alpha.PublicId]);

        // Act
        var result = await harness.UseCase.ExecuteAsync(command);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.FilePublicId, Is.EqualTo(file.PublicId));
        Assert.That(result.Value.Version, Is.EqualTo(file.Version));
        Assert.That(result.Value.Tags, Is.EqualTo(new[] { FileTagDtoFor(alpha), FileTagDtoFor(zebra) }));
        Assert.That(harness.Tags.SharedReads.Single().PublicIds, Is.EquivalentTo(command.TagPublicIds));
        harness.AssertNoWrites();
        harness.AssertCommitted();
    }

    [TestCase(MountStatus.Archived, SpaceStatus.Active, ErrorCodes.Mount.Archived)]
    [TestCase(MountStatus.Active, SpaceStatus.Archived, ErrorCodes.Space.Archived)]
    [TestCase(MountStatus.Active, SpaceStatus.Deleting, ErrorCodes.Common.ResourceNotFound)]
    public async Task ExecuteAsync_ShouldRejectLatestScopeBeforeFileRead(
        MountStatus mountStatus, SpaceStatus spaceStatus, string errorCode)
    {
        // Arrange
        var harness = new Harness(spaceStatus);
        harness.LockedMount = new ContentTreeMountSnapshot(SpaceId, mountStatus);
        var stored = StoredFile();
        harness.FileReader.Seed(stored);

        // Act
        var result = await harness.UseCase.ExecuteAsync(
            new ReplaceFileTagsCommand(harness.Context, stored.File.PublicId, stored.File.Version, []));

        // Assert
        AssertError(result, errorCode);
        Assert.That(harness.Locks.Single().Mode, Is.EqualTo(ContentTreeLockMode.Shared));
        Assert.That(harness.FileReader.Reads, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldMaskFileOutsideMount()
    {
        // Arrange
        var harness = new Harness();
        var stored = StoredFile(mountId: MountId + 1);
        harness.FileReader.Seed(stored);

        // Act
        var result = await harness.UseCase.ExecuteAsync(
            new ReplaceFileTagsCommand(harness.Context, stored.File.PublicId, stored.File.Version, []));

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(harness.Tags.SharedReads, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(ContentLifecycleStatus.Trashing, ErrorCodes.File.InvalidStatus)]
    [TestCase(ContentLifecycleStatus.Trashed, ErrorCodes.File.InvalidStatus)]
    [TestCase(ContentLifecycleStatus.Purging, ErrorCodes.Common.ResourceNotFound)]
    [TestCase(ContentLifecycleStatus.Purged, ErrorCodes.Common.ResourceNotFound)]
    public async Task ExecuteAsync_ShouldRejectUnavailableFileBeforeReadingTags(ContentLifecycleStatus status, string errorCode)
    {
        // Arrange
        var harness = new Harness();
        var stored = StoredFile(status: status);
        harness.FileReader.Seed(stored);
        var command = new ReplaceFileTagsCommand(harness.Context, stored.File.PublicId, stored.File.Version, [TagPublicId]);

        // Act
        var result = await harness.UseCase.ExecuteAsync(command);

        // Assert
        AssertError(result, errorCode);
        Assert.That(harness.Tags.SharedReads, Is.Empty);
        Assert.That(harness.Links.Reads, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldCheckVersionBeforeAncestorOrTagReads()
    {
        // Arrange
        var harness = new Harness();
        var parent = Snapshot(21);
        var stored = StoredFile(parent: parent);
        harness.FileReader.Seed(stored);
        harness.Ancestry.SeedChain([parent]);
        var command = new ReplaceFileTagsCommand(harness.Context, stored.File.PublicId, stored.File.Version - 1, []);

        // Act
        var result = await harness.UseCase.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Common.PreconditionFailed);
        Assert.That(harness.Ancestry.Reads, Is.Empty);
        Assert.That(harness.Tags.SharedReads, Is.Empty);
        Assert.That(harness.Links.Reads, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectActiveFileUnderTrashingAncestor()
    {
        // Arrange
        var harness = new Harness();
        var root = Snapshot(21, status: ContentLifecycleStatus.Trashing);
        var parent = Snapshot(22, parent: root);
        var stored = StoredFile(parent: parent);
        harness.FileReader.Seed(stored);
        harness.Ancestry.SeedChain([root, parent]);
        var command = new ReplaceFileTagsCommand(harness.Context, stored.File.PublicId, stored.File.Version, [TagPublicId]);

        // Act
        var result = await harness.UseCase.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.File.InvalidStatus);
        Assert.That(harness.Ancestry.Reads.Single(), Is.EqualTo((command.Mount.MountId, parent.Folder.Id)));
        Assert.That(harness.Tags.SharedReads, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(null, TagStatus.Active)]
    [TestCase(SpaceId, TagStatus.Deleted)]
    [TestCase(SpaceId + 1, TagStatus.Active)]
    public async Task ExecuteAsync_ShouldMaskUnavailableTagsWithoutChangingFile(long? tagSpaceId, TagStatus status)
    {
        // Arrange
        var harness = new Harness();
        var stored = StoredFile();
        var validTag = StoredTag(TagId + 1, name: "Valid");
        harness.Tags.Seed(validTag);
        if (tagSpaceId is { } spaceId)
        {
            harness.Tags.Seed(StoredTag(spaceId: spaceId, status: status));
        }

        harness.FileReader.Seed(stored);
        var command = new ReplaceFileTagsCommand(harness.Context, stored.File.PublicId, stored.File.Version,
            [validTag.PublicId, TagPublicId]);

        // Act
        var result = await harness.UseCase.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(ErrorCodes.Common.PreconditionFailed)]
    [TestCase(ErrorCodes.Tag.FileTagConflict)]
    public async Task ExecuteAsync_ShouldTranslateSaveConflictAndRollbackAllWrites(string persistenceCode)
    {
        // Arrange
        var harness = new Harness();
        var stored = StoredFile();
        var tag = StoredTag();
        harness.FileReader.Seed(stored);
        harness.Tags.Seed(tag);
        harness.UnitOfWork.SaveChangesFailureFactory = _ => ReadError(persistenceCode);
        var command = new ReplaceFileTagsCommand(harness.Context, stored.File.PublicId, stored.File.Version, [tag.PublicId]);

        // Act
        var result = await harness.UseCase.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Common.PreconditionFailed);
        Assert.That(harness.FileUpdates.Single().ExpectedVersion, Is.EqualTo(stored.File.Version));
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (1, 1, 0) }));
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRollbackSavedChangesOnAnnotationReadFailure()
    {
        // Arrange
        var harness = new Harness();
        var stored = StoredFile();
        var tag = StoredTag();
        harness.FileReader.Seed(stored);
        harness.Tags.Seed(tag);
        var failure = CommonError.DependencyUnavailable();
        harness.Annotations.Failure = failure;
        var command = new ReplaceFileTagsCommand(harness.Context, stored.File.PublicId, stored.File.Version, [tag.PublicId]);

        // Act
        var result = await harness.UseCase.ExecuteAsync(command);

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors.Single(), Is.SameAs(failure));
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (1, 1, 0) }));
        Assert.That(harness.Annotations.Reads.Single(), Is.EqualTo(new[] { stored.File.Id }));
        harness.AssertRolledBack();
    }

    [TestCaseSource(nameof(InvalidCommands))]
    public async Task ExecuteAsync_ShouldRejectInvalidInputBeforeTransaction(ReplaceFileTagsCommand command, string code, string property)
    {
        // Arrange
        var harness = new Harness();

        // Act
        var result = await harness.UseCase.ExecuteAsync(command);

        // Assert
        AssertValidationError(result, code, property);
        Assert.That(harness.Locks, Is.Empty);
        Assert.That(harness.SpaceReader.Reads, Is.Empty);
        Assert.That(harness.FileReader.Reads, Is.Empty);
        Assert.That(harness.Ancestry.Reads, Is.Empty);
        Assert.That(harness.Tags.SharedReads, Is.Empty);
        Assert.That(harness.Links.Reads, Is.Empty);
        Assert.That(harness.Annotations.Reads, Is.Empty);
        harness.AssertNoWrites();
        Assert.That(harness.Transaction.CommitCount, Is.Zero);
        Assert.That(harness.Transaction.RollbackCount, Is.Zero);
    }

    private static IEnumerable<TestCaseData> InvalidCommands()
    {
        var stored = StoredFile();
        var command = new ReplaceFileTagsCommand(AuthorizeReplacement(), stored.File.PublicId, stored.File.Version, [TagPublicId]);
        yield return new TestCaseData(command with { Mount = null! }, ErrorCodes.Mount.AuthorizationContextRequired,
            nameof(ReplaceFileTagsCommand.Mount)).SetName("{m}(missing Mount context)");
        yield return new TestCaseData(command with { FilePublicId = Guid.Empty }, ErrorCodes.Content.InvalidReference,
            nameof(ReplaceFileTagsCommand.FilePublicId)).SetName("{m}(invalid file UUID)");
        yield return new TestCaseData(command with { ExpectedVersion = 0 }, ErrorCodes.File.ExpectedVersionInvalid,
            nameof(ReplaceFileTagsCommand.ExpectedVersion)).SetName("{m}(zero file version)");
        yield return new TestCaseData(command with { TagPublicIds = null! }, ErrorCodes.Tag.FileTagPublicIdsInvalid,
            nameof(ReplaceFileTagsCommand.TagPublicIds)).SetName("{m}(missing tag list)");
        yield return new TestCaseData(command with { TagPublicIds = [TagPublicId, TagPublicId] }, ErrorCodes.Tag.FileTagPublicIdsInvalid,
            nameof(ReplaceFileTagsCommand.TagPublicIds)).SetName("{m}(duplicate tags)");
        yield return new TestCaseData(command with { TagPublicIds = Enumerable.Range(1, 21).Select(i => PublicId(77_000 + i)).ToArray() },
            ErrorCodes.Tag.FileTagPublicIdsInvalid, nameof(ReplaceFileTagsCommand.TagPublicIds)).SetName("{m}(too many tags)");
        yield return new TestCaseData(command with { TagPublicIds = [TagPublicId, Guid.Empty] }, ErrorCodes.Tag.PublicIdInvalid,
            $"{nameof(ReplaceFileTagsCommand.TagPublicIds)}[1]").SetName("{m}(invalid tag UUID)");
    }

    private static FileTag Link(long id, ContentFile file, Tag tag, long? createdByUserId = ActorUserId) =>
        FileTag.Reconstitute(id, file.SpaceId, file.MountId, file.Id, tag.Id, createdByUserId, Now.AddDays(-2), null);

    private sealed class Harness : IContentTreeLock, IFileWriter
    {
        private readonly FakePersistenceSession session = new();

        public Harness(SpaceStatus latestSpaceStatus = SpaceStatus.Active)
        {
            SpaceReader = new FakeSpaceAuthorizationReader(FileTagManager(latestSpaceStatus));
            Tags = new RecordingTagStore(session);
            Links = new RecordingFileTagStore(session);
            Annotations = new RecordingFileAnnotationReader(session);
            Transaction = new FakeTransactionExecutor(session);
            UnitOfWork = new FakeUnitOfWork(session);
            UnitOfWork.BeforeSaveChanges = _ => WritesAtSave.Add((FileUpdates.Count, Links.Adds.Count, Links.Updates.Count));
        }

        public AuthorizedMountContext Context { get; } = AuthorizeReplacement();
        public FakeSpaceAuthorizationReader SpaceReader { get; }
        public RecordingFileReader FileReader { get; } = new();
        public RecordingFolderAncestryReader Ancestry { get; } = new();
        public RecordingTagStore Tags { get; }
        public RecordingFileTagStore Links { get; }
        public RecordingFileAnnotationReader Annotations { get; }
        public FakeUnitOfWork UnitOfWork { get; }
        public FakeTransactionExecutor Transaction { get; }
        public FakeClock Clock { get; } = new(Now);
        public ContentTreeMountSnapshot LockedMount { get; set; } = new(SpaceId, MountStatus.Active);
        public List<(long MountId, ContentTreeLockMode Mode, int SpaceReads, int FileReads)> Locks { get; } = [];
        public List<(ContentFile File, long ExpectedVersion)> FileUpdates { get; } = [];
        public List<(int Files, int AddedLinks, int RemovedLinks)> WritesAtSave { get; } = [];

        public ReplaceFileTagsUseCase UseCase =>
            new(this, SpaceReader, FileReader, Ancestry, Tags, Links, Links, this,
                Annotations, UnitOfWork, Transaction, Clock);

        public void SeedAnnotations(long fileId, params Tag[] tags) =>
            Annotations.Seed(fileId, new FileAnnotationSnapshot(null, null, false,
                tags.Select(tag => new FileTagReadSnapshot(tag.PublicId, tag.Name, tag.NormalizedName, tag.Color)).ToArray()));

        public Task<Result<ContentTreeMountSnapshot?>> AcquireAsync(
            long mountId,
            ContentTreeLockMode mode,
            CancellationToken cancellationToken = default)
        {
            RequireTransaction();
            Locks.Add((mountId, mode, SpaceReader.Reads.Count, FileReader.Reads.Count));
            return Task.FromResult(Result.Ok<ContentTreeMountSnapshot?>(LockedMount));
        }

        public Task<Result> UpdateAsync(ContentFile file, long expectedVersion, CancellationToken cancellationToken = default)
        {
            RequireTransaction();
            FileUpdates.Add((FileTestData.Copy(file), expectedVersion));
            return Task.FromResult(Result.Ok());
        }

        public void AssertNoWrites()
        {
            Assert.That(FileUpdates, Is.Empty);
            Assert.That(Links.Adds, Is.Empty);
            Assert.That(Links.Updates, Is.Empty);
            Assert.That(UnitOfWork.SaveChangesCallCount, Is.Zero);
        }

        public void AssertCommitted()
        {
            Assert.That(Transaction.CommitCount, Is.EqualTo(1));
            Assert.That(Transaction.RollbackCount, Is.Zero);
        }

        public void AssertRolledBack()
        {
            Assert.That(Transaction.CommitCount, Is.Zero);
            Assert.That(Transaction.RollbackCount, Is.EqualTo(1));
        }

        private void RequireTransaction()
        {
            if (!session.IsTransactionActive)
            {
                throw new InvalidOperationException("File tag replacement requires an active transaction.");
            }
        }
    }
}
