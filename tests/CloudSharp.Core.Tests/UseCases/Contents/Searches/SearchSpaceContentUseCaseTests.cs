using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Persistence.Mounts;
using CloudSharp.Core.Abstractions.Persistence.Spaces;
using CloudSharp.Core.Common.Actors;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Memberships;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Core.UseCases.Contents.Searches;
using CloudSharp.TestSupport.Fakes;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Contents.Searches;

[TestFixture]
public sealed class SearchSpaceContentUseCaseTests
{
    [Test]
    public async Task ExecuteAsync_ShouldReturnHitsFromReadableMountsInSearchOrder()
    {
        // Arrange
        var actor = Actor();
        var snapshot = Member(actor, spaceStatus: SpaceStatus.Archived);
        var space = Authorize(actor, snapshot);
        var hidden = Mount(11, visibility: MountVisibility.Private);
        var denied = Mount(12, overwrites:
            [Overwrite(MountOverwriteTargetType.User, actor.UserId, deny: [SpacePermission.FilesRead])]);
        var otherSpace = Mount(13, spaceId: space.SpaceId + 1);
        var granted = Mount(14, visibility: MountVisibility.Private, overwrites:
            [Overwrite(MountOverwriteTargetType.User, actor.UserId, allow: [SpacePermission.MountView])]);
        var archived = Mount(15, status: MountStatus.Archived);
        var authorization = new FakeSpaceAuthorizationReader(snapshot);
        var candidates = new RecordingMountCandidates(
            CandidatePage(true, hidden, denied, otherSpace),
            CandidatePage(false, granted, archived));
        var archivedParent = new FolderAncestor(151, PublicId(151), "Archive", ContentLifecycleStatus.Active);
        var grantedParent = new FolderAncestor(141, PublicId(141), "Shared", ContentLifecycleStatus.Active);
        var archivedHit = FolderHit(152, archived, "Report", archivedParent);
        var grantedHit = FolderHit(142, granted, "Report notes", grantedParent);
        var readers = new ContentSearchTestReaders(new ContentEntryReadPage([archivedHit, grantedHit], "next-position"));
        readers.AncestorChains[archivedParent.Id] = [archivedParent];
        readers.AncestorChains[grantedParent.Id] = [grantedParent];
        var useCase = readers.SpaceUseCase(authorization, candidates);
        var query = new SearchSpaceContentQuery(space, new("report", []), "search-position", Limit: 2);

        // Act
        var result = await useCase.ExecuteAsync(query);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        var hits = result.Value.Items;
        Assert.That(hits.Select(hit => hit.MountPublicId), Is.EqualTo(new[] { archived.PublicId, granted.PublicId }));
        Assert.That(hits.Select(hit => hit.Entry.PublicId), Is.EqualTo(new[] { archivedHit.PublicId, grantedHit.PublicId }));
        Assert.That(hits[0].Ancestors, Is.EqualTo(new[] { new ContentAncestorDto(archivedParent.PublicId, archivedParent.Name) }));
        Assert.That(hits[1].Ancestors, Is.EqualTo(new[] { new ContentAncestorDto(grantedParent.PublicId, grantedParent.Name) }));
        Assert.That(result.Value.NextCursor, Is.EqualTo("next-position"));

        Assert.That(authorization.Reads.Single(), Is.EqualTo((space.SpacePublicId, actor.UserId)));
        Assert.That(candidates.Reads, Is.EqualTo(new (long, string?)[]
        {
            (space.SpaceId, null),
            (space.SpaceId, $"mount-position-{otherSpace.Id}"),
        }));
        var searchRead = readers.SearchReads.Single();
        Assert.That(searchRead.SpaceId, Is.EqualTo(space.SpaceId));
        Assert.That(searchRead.MountIds, Is.EquivalentTo(new[] { granted.Id, archived.Id }));
        Assert.That(searchRead.Cursor, Is.EqualTo("search-position"));
        Assert.That(searchRead.Limit, Is.EqualTo(2));
        var ancestryRead = readers.AncestryReads.Single();
        Assert.That(ancestryRead.SpaceId, Is.EqualTo(space.SpaceId));
        Assert.That(ancestryRead.FolderIds, Is.EquivalentTo(new[] { archivedParent.Id, grantedParent.Id }));
        Assert.That(readers.Annotations.Reads, Is.Empty);
        Assert.That(readers.ScanPolicy.ReadCount, Is.Zero);
    }

    [Test]
    public async Task ExecuteAsync_ShouldReturnEmptyPageWithoutSearchingUnreadableMounts()
    {
        // Arrange
        var actor = Actor();
        var snapshot = Member(actor, [Role(501, permissions: [SpacePermission.MountView])]);
        var space = Authorize(actor, snapshot);
        var authorization = new FakeSpaceAuthorizationReader(snapshot);
        var candidates = new RecordingMountCandidates(CandidatePage(false, Mount(11), Mount(12, visibility: MountVisibility.Private)));
        var readers = new ContentSearchTestReaders();
        var useCase = readers.SpaceUseCase(authorization, candidates);

        // Act
        var result = await useCase.ExecuteAsync(new SearchSpaceContentQuery(space, new("report", [])));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.Items, Is.Empty);
        Assert.That(result.Value.NextCursor, Is.Null);
        readers.AssertNoReads();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRecomputeReadableMountsForEachPage()
    {
        // Arrange
        var actor = Actor();
        var firstRole = Role(501, permissions: [SpacePermission.MountView]);
        var secondRole = Role(502, permissions: [SpacePermission.MountView]);
        var initiallyAuthorized = Member(actor, [firstRole, secondRole], [firstRole.Id]);
        var reassigned = Member(actor, [firstRole, secondRole], [secondRole.Id]);
        var firstMount = Mount(11, overwrites:
            [Overwrite(MountOverwriteTargetType.Role, firstRole.Id, allow: [SpacePermission.FilesRead])]);
        var secondMount = Mount(12, overwrites:
            [Overwrite(MountOverwriteTargetType.Role, secondRole.Id, allow: [SpacePermission.FilesRead])]);
        var authorization = new FakeSpaceAuthorizationReader(initiallyAuthorized, reassigned);
        var mountPage = CandidatePage(false, firstMount, secondMount);
        var candidates = new RecordingMountCandidates(mountPage, mountPage);
        var firstHit = FolderHit(111, firstMount, "Report");
        var secondHit = FolderHit(121, secondMount, "Report notes");
        var readers = new ContentSearchTestReaders(
            new ContentEntryReadPage([firstHit], "next-position"),
            new ContentEntryReadPage([secondHit], null));
        var useCase = readers.SpaceUseCase(authorization, candidates);
        var criteria = new ContentSearchCriteria("report", []);
        var firstQuery = new SearchSpaceContentQuery(Authorize(actor, initiallyAuthorized), criteria, Limit: 1);
        var nextQuery = new SearchSpaceContentQuery(Authorize(actor, initiallyAuthorized), criteria, "next-position", Limit: 2);

        // Act
        var first = await useCase.ExecuteAsync(firstQuery);
        var next = await useCase.ExecuteAsync(nextQuery);

        // Assert
        Assert.That(first.IsSuccess, Is.True);
        Assert.That(next.IsSuccess, Is.True);
        Assert.That(first.Value.Items.Single().MountPublicId, Is.EqualTo(firstMount.PublicId));
        Assert.That(first.Value.NextCursor, Is.EqualTo("next-position"));
        Assert.That(next.Value.Items.Single().MountPublicId, Is.EqualTo(secondMount.PublicId));
        Assert.That(next.Value.NextCursor, Is.Null);
        Assert.That(authorization.Reads, Is.EqualTo(new[]
        {
            (firstQuery.Space.SpacePublicId, actor.UserId),
            (nextQuery.Space.SpacePublicId, actor.UserId),
        }));
        Assert.That(candidates.Reads, Is.EqualTo(new (long, string?)[]
        {
            (firstQuery.Space.SpaceId, null),
            (nextQuery.Space.SpaceId, null),
        }));
        Assert.That(readers.SearchReads, Has.Count.EqualTo(2));
        Assert.That(readers.SearchReads[0].MountIds, Is.EqualTo(new[] { firstMount.Id }));
        Assert.That(readers.SearchReads[1].MountIds, Is.EqualTo(new[] { secondMount.Id }));
        Assert.That(readers.SearchReads[0].Cursor, Is.Null);
        Assert.That(readers.SearchReads[1].Cursor, Is.EqualTo(first.Value.NextCursor));
        Assert.That(readers.SearchReads.Select(read => read.Limit), Is.EqualTo(new[] { 1, 2 }));
    }

    [TestCase(null, ErrorCodes.Auth.SpaceNotFound)]
    [TestCase(SpaceStatus.Deleting, ErrorCodes.Auth.SpaceStateNotAllowed)]
    [TestCase(SpaceStatus.Deleted, ErrorCodes.Auth.SpaceStateNotAllowed)]
    public async Task ExecuteAsync_ShouldRejectUnavailableSpaceBeforeReadingMounts(SpaceStatus? latestStatus, string errorCode)
    {
        // Arrange
        var actor = Actor();
        var space = Authorize(actor, Member(actor));
        var latest = latestStatus is { } status ? Member(actor, spaceStatus: status) : null;
        var authorization = new FakeSpaceAuthorizationReader(latest);
        var candidates = new RecordingMountCandidates();
        var readers = new ContentSearchTestReaders();
        var useCase = readers.SpaceUseCase(authorization, candidates);

        // Act
        var result = await useCase.ExecuteAsync(new SearchSpaceContentQuery(space, new("report", [])));

        // Assert
        AssertError(result, errorCode);
        Assert.That(candidates.Reads, Is.Empty);
        readers.AssertNoReads();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectRevokedSpaceAccessBeforeReadingMounts()
    {
        // Arrange
        var actor = Actor();
        var space = Authorize(actor, Member(actor));
        var authorization = new FakeSpaceAuthorizationReader(
            Member(actor, membershipStatus: SpaceMembershipStatus.Suspended));
        var candidates = new RecordingMountCandidates();
        var readers = new ContentSearchTestReaders();
        var useCase = readers.SpaceUseCase(authorization, candidates);

        // Act
        var result = await useCase.ExecuteAsync(new SearchSpaceContentQuery(space, new("report", [])));

        // Assert
        AssertError(result, ErrorCodes.Auth.SpaceAccessDenied);
        Assert.That(candidates.Reads, Is.Empty);
        readers.AssertNoReads();
    }

    [TestCase(FailingReader.Authorization)]
    [TestCase(FailingReader.MountCandidates)]
    [TestCase(FailingReader.Search)]
    public async Task ExecuteAsync_ShouldPropagateReaderFailure(FailingReader failingReader)
    {
        // Arrange
        var actor = Actor();
        var snapshot = Member(actor);
        var space = Authorize(actor, snapshot);
        var failure = CommonError.DependencyUnavailable();
        ISpaceAuthorizationReader authorization = failingReader == FailingReader.Authorization
            ? new FailingAuthorizationReader(failure)
            : new FakeSpaceAuthorizationReader(snapshot);
        var candidates = new RecordingMountCandidates(CandidatePage(false, Mount(11)))
        {
            Failure = failingReader == FailingReader.MountCandidates ? failure : null,
        };
        var readers = new ContentSearchTestReaders
        {
            SearchFailure = failingReader == FailingReader.Search ? failure : null,
        };
        var useCase = readers.SpaceUseCase(authorization, candidates);

        // Act
        var result = await useCase.ExecuteAsync(new SearchSpaceContentQuery(space, new("report", [])));

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors.Single(), Is.SameAs(failure));
        Assert.That(candidates.Reads, Has.Count.EqualTo(failingReader == FailingReader.Authorization ? 0 : 1));
        Assert.That(readers.SearchReads, Has.Count.EqualTo(failingReader == FailingReader.Search ? 1 : 0));
        readers.AssertNoProjectionReads();
    }

    [TestCaseSource(typeof(ContentSearchValidationCases), nameof(ContentSearchValidationCases.InvalidQueries))]
    public async Task ExecuteAsync_ShouldRejectInvalidSearchInputBeforeReading(
        ContentSearchCriteria? criteria, string? cursor, int limit, string errorCode, string propertyName)
    {
        // Arrange
        var actor = Actor();
        var snapshot = Member(actor);
        var authorization = new FakeSpaceAuthorizationReader(snapshot);
        var candidates = new RecordingMountCandidates();
        var readers = new ContentSearchTestReaders();
        var useCase = readers.SpaceUseCase(authorization, candidates);
        var query = new SearchSpaceContentQuery(Authorize(actor, snapshot), criteria!, cursor, limit);

        // Act
        var result = await useCase.ExecuteAsync(query);

        // Assert
        AssertValidationError(result, errorCode, propertyName);
        Assert.That(authorization.Reads, Is.Empty);
        Assert.That(candidates.Reads, Is.Empty);
        readers.AssertNoReads();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRequireAuthorizedSpaceBeforeReading()
    {
        // Arrange
        var authorization = new FakeSpaceAuthorizationReader();
        var candidates = new RecordingMountCandidates();
        var readers = new ContentSearchTestReaders();
        var useCase = readers.SpaceUseCase(authorization, candidates);

        // Act
        var result = await useCase.ExecuteAsync(new SearchSpaceContentQuery(null!, new("report", [])));

        // Assert
        AssertValidationError(result, ErrorCodes.Space.AuthorizationContextRequired, nameof(SearchSpaceContentQuery.Space));
        Assert.That(authorization.Reads, Is.Empty);
        Assert.That(candidates.Reads, Is.Empty);
        readers.AssertNoReads();
    }

    private static AuthorizedSpaceContext Authorize(CurrentActor actor, SpaceAuthorizationSnapshot snapshot) =>
        SessionSpaceAuthorizationPolicy.Evaluate(
            new SpaceAuthorizationQuery(actor, snapshot.Space.PublicId, [],
                [SpaceStatus.Active, SpaceStatus.Archived], allowSystemAdminBypass: false),
            snapshot).Value;

    private static MountListCandidatePage CandidatePage(bool hasMore, params Mount[] mounts) =>
        new(mounts.Select(mount => new MountListCandidate(mount, $"mount-position-{mount.Id}")).ToArray(), hasMore);

    private static FolderEntryReadSnapshot FolderHit(long id, Mount mount, string name, FolderAncestor? parent = null) =>
        new(id, mount.Id, PublicId(id), parent?.PublicId, name, ContentLifecycleStatus.Active, Now)
        {
            ParentFolderId = parent?.Id,
        };

    private sealed class RecordingMountCandidates(params MountListCandidatePage[] pages) : IMountListCandidateReader
    {
        private readonly Queue<MountListCandidatePage> _pages = new(pages);

        public List<(long SpaceId, string? Cursor)> Reads { get; } = [];
        public IError? Failure { get; init; }

        public Task<Result<MountListCandidatePage>> ReadAsync(
            long spaceId,
            string? cursor,
            int batchSize,
            string? sort,
            bool descending,
            CancellationToken cancellationToken = default)
        {
            Reads.Add((spaceId, cursor));
            return Task.FromResult(Failure is { } failure
                ? Result.Fail<MountListCandidatePage>(failure)
                : Result.Ok(_pages.Dequeue()));
        }
    }

    private sealed class FailingAuthorizationReader(IError failure) : ISpaceAuthorizationReader
    {
        public Task<Result<SpaceAuthorizationSnapshot?>> ReadAsync(
            Guid spacePublicId, long userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Fail<SpaceAuthorizationSnapshot?>(failure));
    }

    public enum FailingReader
    {
        Authorization,
        MountCandidates,
        Search,
    }
}
