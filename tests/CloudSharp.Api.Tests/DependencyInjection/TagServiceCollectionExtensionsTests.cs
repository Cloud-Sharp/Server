using CloudSharp.Api.DependencyInjection;
using CloudSharp.Api.Observability;
using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Persistence.Spaces;
using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Actors;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Domain.Memberships;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Core.Domain.Users;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases;
using CloudSharp.Core.UseCases.Tags.Creations;
using CloudSharp.Core.UseCases.Tags.Deletions;
using CloudSharp.Core.UseCases.Tags.Details;
using CloudSharp.Core.UseCases.Tags.Dtos;
using CloudSharp.Core.UseCases.Tags.FileTagReplacements;
using CloudSharp.Core.UseCases.Tags.Listings;
using CloudSharp.Core.UseCases.Tags.Merges;
using CloudSharp.Core.UseCases.Tags.MetadataUpdates;
using CloudSharp.TestSupport.Fakes;
using FluentResults;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using ContentFile = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Api.Tests.DependencyInjection;

[TestFixture]
public class TagServiceCollectionExtensionsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 6, 0, 0, TimeSpan.Zero);
    private static readonly Guid TagPublicId = Guid.Parse("00000000-0000-7000-8000-000000000301");
    private static readonly Guid SourceTagPublicId = Guid.Parse("00000000-0000-7000-8000-000000000302");
    private static readonly Guid FilePublicId = Guid.Parse("00000000-0000-7000-8000-000000000801");

    [Test]
    public async Task AddTagServices_ShouldListTagsWithRegisteredReader()
    {
        // Arrange
        var tag = Tag.Reconstitute(
            301, TagPublicId, 7, 21, null, "Reports", "REPORTS", "#336699", TagStatus.Active, 1, Now, Now, null);
        using var provider = BuildProvider(new StubTagPorts(new TagReadPage([tag], "next-position")));
        using var scope = provider.CreateScope();
        var useCase = scope.ServiceProvider.GetRequiredService<IUseCase<ListTagsQuery, TagPageDto>>();

        // Act
        var result = await useCase.ExecuteAsync(new ListTagsQuery(CreateMountContext().Space));

        // Assert
        Assert.That(useCase, Is.TypeOf<LoggingUseCaseDecorator<ListTagsQuery, TagPageDto>>());
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.Items.Select(item => item.TagPublicId), Is.EqualTo(new[] { TagPublicId }));
        Assert.That(result.Value.NextCursor, Is.EqualTo("next-position"));
    }

    [TestCaseSource(nameof(MissingResourceRequests))]
    public async Task AddTagServices_ShouldReturnResourceNotFoundFromRegisteredPorts(
        Func<IServiceProvider, AuthorizedMountContext, Task<IResultBase>> execute)
    {
        // Arrange
        // 포트가 주입되지 않은 유즈케이스는 포트를 부르기 전에 DEPENDENCY_UNAVAILABLE을 반환한다.
        using var provider = BuildProvider(new StubTagPorts(new TagReadPage([], null)));
        using var scope = provider.CreateScope();

        // Act
        var result = await execute(scope.ServiceProvider, CreateMountContext());

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(
            result.Errors.Select(error => error.Metadata[CloudSharpError.ErrorCodeMetadataKey]),
            Is.EqualTo(new[] { ErrorCodes.Common.ResourceNotFound }));
    }

    private static IEnumerable<TestCaseData> MissingResourceRequests()
    {
        yield return Request<GetTagQuery, TagResultDto>(
                mount => new GetTagQuery(mount.Space, TagPublicId))
            .SetName("Tag detail reads a missing tag");
        yield return Request<CreateTagCommand, TagResultDto>(
                mount => new CreateTagCommand(mount.Space, "Reports", "#336699"))
            .SetName("Tag creation reads a missing space");
        yield return Request<UpdateTagCommand, TagResultDto>(
                mount => new UpdateTagCommand(mount.Space, TagPublicId, 1, Name: "Archive"))
            .SetName("Tag update reads a missing space");
        yield return Request<DeleteTagCommand, DeleteTagResultDto>(
                mount => new DeleteTagCommand(mount.Space, TagPublicId, 1))
            .SetName("Tag deletion reads a missing space");
        yield return Request<MergeTagsCommand, TagResultDto>(
                mount => new MergeTagsCommand(mount.Space, TagPublicId, 1, [SourceTagPublicId]))
            .SetName("Tag merge reads a missing space");
        yield return Request<ReplaceFileTagsCommand, FileTagSetResultDto>(
                mount => new ReplaceFileTagsCommand(mount, FilePublicId, 1, []))
            .SetName("File tag replacement locks a missing mount");
    }

    private static TestCaseData Request<TInput, TOutput>(Func<AuthorizedMountContext, TInput> createInput)
    {
        Func<IServiceProvider, AuthorizedMountContext, Task<IResultBase>> execute = async (services, mount) =>
            await services.GetRequiredService<IUseCase<TInput, TOutput>>().ExecuteAsync(createInput(mount));
        return new TestCaseData(execute);
    }

    private static ServiceProvider BuildProvider(StubTagPorts ports)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ITagListReader>(ports);
        services.AddSingleton<ITagReader>(ports);
        services.AddSingleton<ITagNameConflictReader>(ports);
        services.AddSingleton<ITagWriter>(ports);
        services.AddSingleton<IFileTagReader>(ports);
        services.AddSingleton<IFileTagWriter>(ports);
        services.AddSingleton<IContentTreeLock>(ports);
        services.AddSingleton<IFileReader>(ports);
        services.AddSingleton<IFolderAncestryReader>(ports);
        services.AddSingleton<IFileWriter>(ports);
        services.AddSingleton<IFileAnnotationReader>(ports);
        services.AddSingleton<ISpaceRepository>(new FakeSpaceRepository());
        services.AddSingleton<ISpaceAuthorizationReader>(new FakeSpaceAuthorizationReader());
        services.AddSingleton<IUnitOfWork>(new FakeUnitOfWork(new FakePersistenceSession()));
        services.AddSingleton<ITransactionExecutor>(new FakeTransactionExecutor());
        services.AddSingleton<IClock>(new FakeClock(Now));
        services.AddTagServices();
        return services.BuildServiceProvider(validateScopes: true);
    }

    private static AuthorizedMountContext CreateMountContext()
    {
        var actor = CurrentActor.ForSession(
            21,
            Guid.Parse("00000000-0000-7000-8000-000000000021"),
            SystemRole.User,
            Guid.Parse("00000000-0000-7000-8000-000000000921"));
        var space = Space.Reconstitute(
            7,
            Guid.Parse("00000000-0000-7000-8000-000000000007"),
            actor.UserId,
            "Space",
            null,
            SpaceStatus.Active,
            null,
            0,
            0,
            1,
            Now,
            Now,
            null,
            null,
            null);
        var mount = Mount.Reconstitute(
            11,
            Guid.Parse("00000000-0000-7000-8000-000000000011"),
            space.Id,
            "Mount",
            MountVisibility.Public,
            MountStatus.Active,
            1,
            Now,
            Now,
            null,
            []);
        var query = new MountAuthorizationQuery(
            actor,
            space.PublicId,
            mount.PublicId,
            [SpacePermission.FilesRead],
            [SpaceStatus.Active],
            [MountStatus.Active]);
        return MountAuthorizationPolicy.Evaluate(
            query,
            new SpaceAuthorizationSnapshot(space, null, []),
            mount).Value;
    }

    /// <summary>
    /// 태그 목록은 지정한 페이지를, 태그 조회와 Mount 잠금은 없는 리소스를 반환한다. 유즈케이스가 그 전에 끝나므로
    /// 나머지 포트는 호출되지 않는다.
    /// </summary>
    private sealed class StubTagPorts(TagReadPage tagPage)
        : ITagListReader, ITagReader, ITagNameConflictReader, ITagWriter, IFileTagReader, IFileTagWriter,
            IContentTreeLock, IFileReader, IFolderAncestryReader, IFileWriter, IFileAnnotationReader
    {
        Task<Result<TagReadPage>> ITagListReader.ReadPageAsync(
            long spaceId, string? cursor, int limit, TagListSort sort, bool descending,
            CancellationToken cancellationToken) =>
            Task.FromResult(Result.Ok(tagPage));

        Task<Result<Tag?>> ITagReader.ReadAsync(long spaceId, Guid tagPublicId, CancellationToken cancellationToken) =>
            Task.FromResult(Result.Ok<Tag?>(null));

        Task<Result<ContentTreeMountSnapshot?>> IContentTreeLock.AcquireAsync(
            long mountId, ContentTreeLockMode mode, CancellationToken cancellationToken) =>
            Task.FromResult(Result.Ok<ContentTreeMountSnapshot?>(null));

        Task<Result<IReadOnlyList<Tag>>> ITagReader.ReadForUpdateAsync(
            long spaceId, IReadOnlyCollection<Guid> tagPublicIds, CancellationToken cancellationToken) =>
            throw Unused();

        Task<Result<IReadOnlyList<Tag>>> ITagReader.ReadActiveForShareAsync(
            long spaceId, IReadOnlyCollection<Guid> tagPublicIds, CancellationToken cancellationToken) =>
            throw Unused();

        Task<Result<bool>> ITagNameConflictReader.ExistsAsync(
            long spaceId, string normalizedName, long? excludedTagId, CancellationToken cancellationToken) =>
            throw Unused();

        Task<Result> ITagWriter.AddAsync(Tag tag, CancellationToken cancellationToken) => throw Unused();

        Task<Result> ITagWriter.UpdateAsync(Tag tag, long expectedVersion, CancellationToken cancellationToken) =>
            throw Unused();

        Task<Result<IReadOnlyList<FileTag>>> IFileTagReader.ReadActiveAsync(
            long fileId, CancellationToken cancellationToken) =>
            throw Unused();

        Task<Result> IFileTagWriter.AddAsync(FileTag link, CancellationToken cancellationToken) => throw Unused();

        Task<Result> IFileTagWriter.UpdateAsync(FileTag link, CancellationToken cancellationToken) => throw Unused();

        Task<Result> IFileTagWriter.RemoveByTagAsync(
            long tagId, DateTimeOffset deletedAt, CancellationToken cancellationToken) =>
            throw Unused();

        Task<Result> IFileTagWriter.MergeByTagAsync(
            long sourceTagId, long targetTagId, DateTimeOffset deletedAt, CancellationToken cancellationToken) =>
            throw Unused();

        Task<Result<FileReadSnapshot?>> IFileReader.ReadAsync(
            long mountId, Guid filePublicId, CancellationToken cancellationToken) =>
            throw Unused();

        Task<Result<ContentFile?>> IFileReader.FindByIdAsync(long fileId, CancellationToken cancellationToken) =>
            throw Unused();

        Task<Result<IReadOnlyList<FolderAncestor>>> IFolderAncestryReader.ReadAsync(
            long mountId, long folderId, CancellationToken cancellationToken) =>
            throw Unused();

        Task<Result> IFileWriter.UpdateAsync(
            ContentFile file, long expectedVersion, CancellationToken cancellationToken) =>
            throw Unused();

        Task<Result<IReadOnlyDictionary<long, FileAnnotationSnapshot>>> IFileAnnotationReader.ReadAsync(
            IReadOnlyCollection<long> fileIds, CancellationToken cancellationToken) =>
            throw Unused();

        private static NotSupportedException Unused() =>
            new("The use case returns before it reaches this port.");
    }
}
