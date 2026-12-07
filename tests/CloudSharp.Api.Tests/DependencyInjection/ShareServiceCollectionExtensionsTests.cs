using CloudSharp.Api.DependencyInjection;
using CloudSharp.Api.Observability;
using CloudSharp.Core.UseCases;
using CloudSharp.Core.UseCases.Shares.Creations;
using CloudSharp.Core.UseCases.Shares.Dtos;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace CloudSharp.Api.Tests.DependencyInjection;

public sealed class ShareServiceCollectionExtensionsTests
{
    [Test]
    public void AddCloudSharpApplication_ResolvesShareCreationWithLogging()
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
        using var scope = provider.CreateScope();
        var useCase = scope.ServiceProvider.GetRequiredService<IUseCase<CreateShareLinkCommand, CreateShareLinkResultDto>>();

        Assert.That(useCase, Is.TypeOf<LoggingUseCaseDecorator<CreateShareLinkCommand, CreateShareLinkResultDto>>());
    }
}
