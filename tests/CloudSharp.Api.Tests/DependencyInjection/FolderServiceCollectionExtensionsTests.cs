using CloudSharp.Api.DependencyInjection;
using CloudSharp.Api.Observability;
using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Common.Actors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Memberships;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Domain.Users;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases;
using CloudSharp.Core.UseCases.Contents;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Core.UseCases.Contents.Listings;
using CloudSharp.Core.UseCases.Contents.Searches;
using CloudSharp.Core.UseCases.Files.AdminDetails;
using CloudSharp.Core.UseCases.Files.AdminListings;
using CloudSharp.Core.UseCases.Files.Details;
using CloudSharp.Core.UseCases.Files.Dtos;
using CloudSharp.Core.UseCases.Files.MalwareReleases;
using CloudSharp.Core.UseCases.Files.MetadataUpdates;
using CloudSharp.Core.UseCases.Folders.Creations;
using CloudSharp.Core.UseCases.Folders.Details;
using CloudSharp.Core.UseCases.Folders.Dtos;
using CloudSharp.Core.UseCases.Folders.MetadataUpdates;
using FluentResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace CloudSharp.Api.Tests.DependencyInjection;

[TestFixture]
public class FolderServiceCollectionExtensionsTests
{
    [Test]
    public void AddCloudSharpApplication_ShouldRegisterScopedLoggedContentUseCases()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TokenHashing:ActiveKey"] = Convert.ToBase64String(new byte[32]),
                ["ConnectionStrings:PostgreSql"] = "Host=localhost;Database=cloudsharp_test;Username=test;Password=test",
                ["ConnectionStrings:Redis"] = "localhost:6379",
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();

        services.AddCloudSharpApplication(configuration);

        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var firstScope = provider.CreateScope();
        using var secondScope = provider.CreateScope();

        AssertRegistration<ListContentChildrenQuery, ContentEntryPageDto, ListContentChildrenUseCase>(firstScope, secondScope);
        AssertRegistration<SearchMountContentQuery, ContentSearchPageDto, SearchMountContentUseCase>(firstScope, secondScope);
        AssertRegistration<SearchSpaceContentQuery, ContentSearchPageDto, SearchSpaceContentUseCase>(firstScope, secondScope);
        AssertRegistration<GetFolderQuery, FolderResultDto, GetFolderUseCase>(firstScope, secondScope);
        AssertRegistration<CreateFolderCommand, FolderResultDto, CreateFolderUseCase>(firstScope, secondScope);
        AssertRegistration<UpdateFolderCommand, FolderResultDto, UpdateFolderUseCase>(firstScope, secondScope);
        AssertRegistration<GetFileQuery, FileResultDto, GetFileUseCase>(firstScope, secondScope);
        AssertRegistration<UpdateFileCommand, FileResultDto, UpdateFileUseCase>(firstScope, secondScope);
        AssertRegistration<ListAdminFilesQuery, AdminFilePageDto, ListAdminFilesUseCase>(firstScope, secondScope);
        AssertRegistration<GetAdminFileQuery, AdminFileResultDto, GetAdminFileUseCase>(firstScope, secondScope);
        AssertRegistration<ReleaseFileMalwareCommand, AdminFileResultDto, ReleaseFileMalwareUseCase>(firstScope, secondScope);
    }

    [Test]
    public async Task AdminFileUseCases_ShouldReturnFieldErrorsBeforeExecutingBusinessLogic()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFileServices();
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var admin = new AuthorizedAdminContext(
            CurrentActor.ForSession(1, Guid.CreateVersion7(), SystemRole.SystemAdmin, Guid.NewGuid()));

        var list = scope.ServiceProvider.GetRequiredService<IUseCase<ListAdminFilesQuery, AdminFilePageDto>>();
        var detail = scope.ServiceProvider.GetRequiredService<IUseCase<GetAdminFileQuery, AdminFileResultDto>>();
        var release = scope.ServiceProvider.GetRequiredService<IUseCase<ReleaseFileMalwareCommand, AdminFileResultDto>>();

        var invalidList = await list.ExecuteAsync(new ListAdminFilesQuery(admin, (FileScanStatus)0));
        var invalidDetail = await detail.ExecuteAsync(new GetAdminFileQuery(admin, Guid.Empty));
        var invalidRelease = await release.ExecuteAsync(
            new ReleaseFileMalwareCommand(admin, Guid.CreateVersion7(), 1, " "));

        Assert.Multiple(() =>
        {
            Assert.That(invalidList.Errors.Single().Metadata["PropertyName"],
                Is.EqualTo(nameof(ListAdminFilesQuery.ScanStatus)));
            Assert.That(invalidDetail.Errors.Single().Metadata["PropertyName"],
                Is.EqualTo(nameof(GetAdminFileQuery.FilePublicId)));
            Assert.That(invalidRelease.Errors.Single().Metadata["PropertyName"],
                Is.EqualTo(nameof(ReleaseFileMalwareCommand.Reason)));
        });
    }

    [Test]
    public async Task AddContentServices_ShouldExecuteMixedPageWithRegisteredReaders()
    {
        // Arrange
        var now = new DateTimeOffset(2026, 11, 24, 4, 30, 0, TimeSpan.Zero);
        ContentEntryReadSnapshot[] snapshots =
        [
            new FolderEntryReadSnapshot(
                101, 11, Guid.Parse("00000000-0000-7000-8000-000000000101"), null,
                "Documents", ContentLifecycleStatus.Active, now),
            new FileEntryReadSnapshot(
                801, 11, Guid.Parse("00000000-0000-7000-8000-000000000801"), null,
                "Report.pdf", ContentLifecycleStatus.Active, now,
                2048, "application/pdf", FileScanStatus.Passed, null),
        ];
        var readers = new MixedContentReaders(new ContentEntryReadPage(snapshots, "next-position"));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IFolderReader>(readers);
        services.AddSingleton<IContentChildrenReader>(readers);
        services.AddSingleton<IFileAnnotationReader>(readers);
        services.AddSingleton<IMalwareScanPolicyReader>(readers);
        services.AddContentServices();
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var useCase = scope.ServiceProvider.GetRequiredService<IUseCase<ListContentChildrenQuery, ContentEntryPageDto>>();

        // Act
        var result = await useCase.ExecuteAsync(new ListContentChildrenQuery(CreateMountContext(now)));

        // Assert
        Assert.That(useCase, Is.TypeOf<LoggingUseCaseDecorator<ListContentChildrenQuery, ContentEntryPageDto>>());
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.Items.Select(item => item.EntryType),
            Is.EqualTo(new[] { ContentEntryType.Folder, ContentEntryType.File }));
        Assert.That(result.Value.NextCursor, Is.EqualTo("next-position"));
    }

    private static AuthorizedMountContext CreateMountContext(DateTimeOffset now)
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
            now,
            now,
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
            now,
            now,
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

    private static void AssertRegistration<TInput, TOutput, TUseCase>(IServiceScope firstScope, IServiceScope secondScope)
        where TUseCase : class, IUseCase<TInput, TOutput>
    {
        var firstProvider = firstScope.ServiceProvider;
        var secondProvider = secondScope.ServiceProvider;
        var decorated = firstProvider.GetRequiredService<IUseCase<TInput, TOutput>>();
        var concrete = firstProvider.GetRequiredService<TUseCase>();

        Assert.Multiple(() =>
        {
            Assert.That(firstProvider.GetServices<IUseCase<TInput, TOutput>>(), Is.EqualTo(new[] { decorated }));
            Assert.That(decorated, Is.TypeOf<LoggingUseCaseDecorator<TInput, TOutput>>());
            Assert.That(firstProvider.GetRequiredService<IUseCase<TInput, TOutput>>(), Is.SameAs(decorated));
            Assert.That(secondProvider.GetRequiredService<IUseCase<TInput, TOutput>>(), Is.Not.SameAs(decorated));
            Assert.That(firstProvider.GetRequiredService<TUseCase>(), Is.SameAs(concrete));
            Assert.That(secondProvider.GetRequiredService<TUseCase>(), Is.Not.SameAs(concrete));
        });
    }

    private sealed class MixedContentReaders(ContentEntryReadPage page)
        : IFolderReader, IContentChildrenReader, IFileAnnotationReader, IMalwareScanPolicyReader
    {
        public Task<Result<FolderReadSnapshot?>> ReadAsync(
            long mountId,
            Guid folderPublicId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Ok<FolderReadSnapshot?>(null));

        public Task<Result<ContentEntryReadPage>> ReadAsync(
            long spaceId,
            long mountId,
            long? parentFolderId,
            string? cursor,
            int limit,
            ContentEntryTypeFilter type,
            ContentChildrenSort sort,
            bool descending,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Ok(page));

        public Task<Result<IReadOnlyDictionary<long, FileAnnotationSnapshot>>> ReadAsync(
            IReadOnlyCollection<long> fileIds,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Ok<IReadOnlyDictionary<long, FileAnnotationSnapshot>>(
                new Dictionary<long, FileAnnotationSnapshot>()));

        public Task<Result<MalwareScanPolicy>> ReadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Ok(MalwareScanPolicy.Default));
    }
}
