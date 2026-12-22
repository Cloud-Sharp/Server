using CloudSharp.Api.DependencyInjection;
using CloudSharp.Api.Hosting;
using CloudSharp.Api.Observability;
using CloudSharp.Core.UseCases;
using CloudSharp.Core.UseCases.Notifications.Dtos;
using CloudSharp.Core.UseCases.Notifications.Projections;
using CloudSharp.Core.UseCases.Workers.DeadLetterConfirmations;
using CloudSharp.Core.UseCases.Workers.Dtos;
using CloudSharp.Core.UseCases.Workers.LeaseRenewals;
using CloudSharp.Core.Workers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace CloudSharp.Api.Tests.DependencyInjection;

[TestFixture]
public sealed class WorkerJobServiceCollectionExtensionsTests
{
    [TestCase("--worker")]
    [TestCase("--notification-worker")]
    public void CreateBuilder_ShouldResolveScopedWorkerJobs(string mode)
    {
        var builder = WorkerHost.CreateBuilder([
            mode, "--ConnectionStrings:PostgreSql=Host=localhost;Database=cloudsharp_test",
            "--ConnectionStrings:Redis=localhost:6379"
        ])!;

        using var host = builder.Build();
        AssertRegistrations(host.Services);
    }

    [Test]
    public void AddCloudSharpApplication_ShouldResolveScopedWorkerJobs()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["TokenHashing:ActiveKey"] = Convert.ToBase64String(new byte[32]),
            ["ConnectionStrings:PostgreSql"] = "Host=localhost;Database=cloudsharp_test",
            ["ConnectionStrings:Redis"] = "localhost:6379",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCloudSharpApplication(config);

        using var provider = services.BuildServiceProvider(validateScopes: true);
        AssertRegistrations(provider);
    }

    private static void AssertRegistrations(IServiceProvider services)
    {
        using var first = services.CreateScope();
        using var second = services.CreateScope();
        var pipeline = first.ServiceProvider.GetRequiredService<IWorkerJobPipeline>();
        Assert.That(pipeline, Is.TypeOf<WorkerJobPipeline>());
        Assert.That(first.ServiceProvider.GetServices<IWorkerJobPipeline>(), Is.EqualTo(new[] { pipeline }));
        Assert.That(second.ServiceProvider.GetRequiredService<IWorkerJobPipeline>(), Is.Not.SameAs(pipeline));
        AssertLogged<ProjectNotificationsCommand, ProjectNotificationsResultDto, ProjectNotificationsUseCase>();
        AssertLogged<RenewJobLeaseCommand, RenewJobLeaseResultDto, RenewJobLeaseUseCase>();
        AssertLogged<ConfirmJobDeadLetterCommand, ConfirmJobDeadLetterResultDto, ConfirmJobDeadLetterUseCase>();

        void AssertLogged<TInput, TOutput, TUseCase>() where TUseCase : class, IUseCase<TInput, TOutput>
        {
            var instance = first.ServiceProvider.GetRequiredService<IUseCase<TInput, TOutput>>();
            Assert.That(instance, Is.TypeOf<LoggingUseCaseDecorator<TInput, TOutput>>());
            Assert.That(first.ServiceProvider.GetServices<IUseCase<TInput, TOutput>>(), Is.EqualTo(new[] { instance }));
            Assert.That(second.ServiceProvider.GetRequiredService<IUseCase<TInput, TOutput>>(), Is.Not.SameAs(instance));
            Assert.That(first.ServiceProvider.GetRequiredService<TUseCase>(), Is.TypeOf<TUseCase>());
        }
    }
}
