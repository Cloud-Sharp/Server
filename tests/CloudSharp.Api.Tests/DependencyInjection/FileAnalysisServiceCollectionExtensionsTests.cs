using CloudSharp.Api.DependencyInjection;
using CloudSharp.Api.Hosting;
using CloudSharp.Api.Observability;
using CloudSharp.Api.Workers;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Common.Actors;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Users;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases;
using CloudSharp.Core.UseCases.FileAnalyses;
using CloudSharp.Core.UseCases.FileAnalyses.AdminListings;
using CloudSharp.Core.UseCases.FileAnalyses.AdminRetries;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using CloudSharp.Core.UseCases.FileAnalyses.FailedListings;
using CloudSharp.Core.UseCases.FileAnalyses.Retries;
using FluentResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NUnit.Framework;

namespace CloudSharp.Api.Tests.DependencyInjection;

[TestFixture]
public sealed class FileAnalysisServiceCollectionExtensionsTests
{
    [Test]
    public void AddCloudSharpApplication_ShouldResolveFileAnalysisUseCasesWithTheirPorts()
    {
        using var provider = ApiServices(Configuration()).BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();

        AssertResolved<ListFailedFileAnalysesQuery, FileAnalysisPageDto, ListFailedFileAnalysesUseCase>();
        AssertResolved<RetryFileAnalysisCommand, FileAnalysisDto, RetryFileAnalysisUseCase>();
        AssertResolved<ListAdminFailedFileAnalysesQuery, AdminFileAnalysisPageDto, ListAdminFailedFileAnalysesUseCase>();
        AssertResolved<RetryAdminFileAnalysisCommand, AdminFileAnalysisDto, RetryAdminFileAnalysisUseCase>();

        void AssertResolved<TInput, TOutput, TUseCase>() where TUseCase : class, IUseCase<TInput, TOutput>
        {
            Assert.That(scope.ServiceProvider.GetRequiredService<IUseCase<TInput, TOutput>>(),
                Is.TypeOf<LoggingUseCaseDecorator<TInput, TOutput>>());
            Assert.That(scope.ServiceProvider.GetRequiredService<TUseCase>(), Is.TypeOf<TUseCase>());
            // 포트 없이 만들 수 있는 생성자가 남아 있으면 등록 누락이 실행 중에야 드러난다.
            Assert.That(typeof(TUseCase).GetConstructors().Single().GetParameters(), Is.Not.Empty);
        }
    }

    [Test]
    public async Task AddCloudSharpApplication_ShouldReadFailuresThroughTheRegisteredPort()
    {
        var services = ApiServices(Configuration());
        var reader = new StubFailedReader();
        services.AddScoped<IFailedFileAnalysisReader>(_ => reader);
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var admin = new AuthorizedAdminContext(
            CurrentActor.ForSession(1, Guid.CreateVersion7(), SystemRole.SystemAdmin, Guid.CreateVersion7()));

        var result = await scope.ServiceProvider
            .GetRequiredService<IUseCase<ListAdminFailedFileAnalysesQuery, AdminFileAnalysisPageDto>>()
            .ExecuteAsync(new ListAdminFailedFileAnalysesQuery(admin, FileAnalysisType.Metadata));

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.NextCursor, Is.EqualTo("next"));
        Assert.That(reader.Types, Is.EqualTo(new FileAnalysisType?[] { FileAnalysisType.Metadata }));
    }

    [Test]
    public void Hosts_ShouldResolveTheSameAnalysisSettings()
    {
        var values = new (string, string)[]
        {
            ("Workers:FileAnalysis:Executors:Metadata:Provider", "magika"),
            ("Workers:FileAnalysis:Executors:Metadata:ModelVersion", "standard_v3"),
            ("Workers:FileAnalysis:Executors:MalwareScan:Provider", "clamav"),
            ("Workers:FileAnalysis:Executors:MalwareScan:MaxAttempts", "5"),
            ("Workers:FileAnalysis:Retry:Jitter", "00:00:01"),
        };
        using var api = ApiServices(Configuration(values)).BuildServiceProvider();
        using var worker = WorkerHost.CreateBuilder(["--worker",
            "--ConnectionStrings:PostgreSql=Host=localhost;Database=cloudsharp_test", "--ConnectionStrings:Redis=localhost:6379",
            .. values.Select(value => $"--{value.Item1}={value.Item2}")])!.Build();

        var expected = worker.Services.GetServices<FileAnalysisWorkerSettings>().Single();
        var actual = api.GetServices<FileAnalysisWorkerSettings>().Single();

        Assert.That(actual.Executors, Is.EquivalentTo(expected.Executors));
        Assert.That(actual with { Executors = expected.Executors }, Is.EqualTo(expected));
        Assert.That(actual.Executors[FileAnalysisType.Metadata],
            Is.EqualTo(new FileAnalysisExecutorSettings(1, "magika", "standard_v3", 3, TimeSpan.FromMinutes(2))));
    }

    [Test]
    public void AddCloudSharpApplication_ShouldNotRegisterAnalysisWorkers()
    {
        var services = ApiServices(Configuration());

        Assert.That(services.Where(service => service.ServiceType == typeof(IHostedService)
            && service.ImplementationType?.Assembly == typeof(ConsumerGroupWorker).Assembly), Is.Empty);
        Assert.That(services.Any(service => service.ServiceType == typeof(IHostedService)
            && service.ImplementationFactory is not null), Is.False);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        Assert.That(scope.ServiceProvider.GetServices<IJobHandler>().Select(handler => handler.EventType),
            Has.None.EqualTo("FileAnalysisPlanned"));
    }

    [Test]
    public void AddCloudSharpApplication_ShouldRejectAnUnsupportedAnalysisSchemaVersion()
    {
        const string key = "Workers:FileAnalysis:Executors:Metadata:SchemaVersion";

        Assert.That(() => ApiServices(Configuration((key, "2"))),
            Throws.InvalidOperationException.With.Message.Contains(key));
    }

    private static ServiceCollection ApiServices(IConfiguration configuration)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCloudSharpApplication(configuration);
        return services;
    }

    private static IConfiguration Configuration(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>(
            values.Select(value => KeyValuePair.Create(value.Key, (string?)value.Value)))
        {
            ["TokenHashing:ActiveKey"] = Convert.ToBase64String(new byte[32]),
            ["ConnectionStrings:PostgreSql"] = "Host=localhost;Database=cloudsharp_test",
            ["ConnectionStrings:Redis"] = "localhost:6379",
        }).Build();

    private sealed class StubFailedReader : IFailedFileAnalysisReader
    {
        public List<FileAnalysisType?> Types { get; } = [];

        public Task<Result<FailedFileAnalysisReadPage>> ReadMountPageAsync(
            long mountId, FileAnalysisType? analysisType, string? cursor, int limit,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Result<AdminFailedFileAnalysisReadPage>> ReadAdminPageAsync(
            FileAnalysisType? analysisType, string? cursor, int limit, CancellationToken cancellationToken = default)
        {
            Types.Add(analysisType);
            return Task.FromResult(Result.Ok(new AdminFailedFileAnalysisReadPage([], "next")));
        }
    }
}
