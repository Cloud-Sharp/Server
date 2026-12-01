using CloudSharp.Api.DependencyInjection;
using CloudSharp.Api.Observability;
using CloudSharp.Core.UseCases;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Core.UseCases.Contents.Listings;
using CloudSharp.Core.UseCases.Files.Details;
using CloudSharp.Core.UseCases.Files.Dtos;
using CloudSharp.Core.UseCases.Files.MetadataUpdates;
using CloudSharp.Core.UseCases.Folders.Creations;
using CloudSharp.Core.UseCases.Folders.Details;
using CloudSharp.Core.UseCases.Folders.Dtos;
using CloudSharp.Core.UseCases.Folders.MetadataUpdates;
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
        AssertRegistration<GetFolderQuery, FolderResultDto, GetFolderUseCase>(firstScope, secondScope);
        AssertRegistration<CreateFolderCommand, FolderResultDto, CreateFolderUseCase>(firstScope, secondScope);
        AssertRegistration<UpdateFolderCommand, FolderResultDto, UpdateFolderUseCase>(firstScope, secondScope);
        AssertRegistration<GetFileQuery, FileResultDto, GetFileUseCase>(firstScope, secondScope);
        AssertRegistration<UpdateFileCommand, FileResultDto, UpdateFileUseCase>(firstScope, secondScope);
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
}
