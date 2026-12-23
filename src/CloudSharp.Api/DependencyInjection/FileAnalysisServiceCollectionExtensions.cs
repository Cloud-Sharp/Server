using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.UseCases.FileAnalyses;
using CloudSharp.Core.UseCases.FileAnalyses.AdminListings;
using CloudSharp.Core.UseCases.FileAnalyses.AdminRetries;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using CloudSharp.Core.UseCases.FileAnalyses.FailedListings;
using CloudSharp.Core.UseCases.FileAnalyses.Retries;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CloudSharp.Api.DependencyInjection;

internal static class FileAnalysisServiceCollectionExtensions
{
    /// <summary>API가 부르는 실패 목록과 수동 재시도를 등록한다. 분석을 실행하는 Worker 작업은 여기서 시작하지 않는다.</summary>
    internal static void AddFileAnalysisServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddFileAnalysisSettings(configuration);
        services.AddLoggedUseCase<ListFailedFileAnalysesQuery, FileAnalysisPageDto, ListFailedFileAnalysesUseCase>();
        services.AddLoggedUseCase<RetryFileAnalysisCommand, FileAnalysisDto, RetryFileAnalysisUseCase>();
        services.AddLoggedUseCase<
            ListAdminFailedFileAnalysesQuery, AdminFileAnalysisPageDto, ListAdminFailedFileAnalysesUseCase>();
        services.AddLoggedUseCase<RetryAdminFileAnalysisCommand, AdminFileAnalysisDto, RetryAdminFileAnalysisUseCase>();
    }

    /// <summary>
    /// 실행기의 schema version·이름·버전과 재시도 설정을 등록한다. API의 수동 재시도와 Worker의 자동 계획이 새 실행에 같은
    /// 값을 기록하도록 두 호스트가 함께 쓴다.
    /// </summary>
    internal static void AddFileAnalysisSettings(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection("Workers:FileAnalysis");
        var executors = Enum.GetValues<FileAnalysisType>().ToDictionary(type => type, type =>
        {
            var executor = section.GetSection($"Executors:{type}");
            var schemaVersion = executor.GetValue("SchemaVersion", 1);
            if (!FileAnalysis.SupportsSchemaVersion(schemaVersion))
                throw new InvalidOperationException($"Unsupported analysis schema version at '{executor.Path}:SchemaVersion'.");
            return new FileAnalysisExecutorSettings(schemaVersion,
                executor["Provider"], executor["ModelVersion"], executor.GetValue("MaxAttempts", 3),
                executor.GetValue("Timeout", TimeSpan.FromMinutes(2)));
        });
        var retry = new FileAnalysisRetrySettings(
            section.GetValue("Retry:InitialBackoff", TimeSpan.FromSeconds(30)),
            section.GetValue("Retry:MaximumBackoff", TimeSpan.FromMinutes(5)),
            section.GetValue("Retry:Jitter", TimeSpan.FromSeconds(5)));
        var maintenance = new FileAnalysisMaintenanceSettings(
            section.GetValue("Maintenance:GracePeriod", TimeSpan.FromMinutes(1)),
            section.GetValue("Maintenance:UnplannedFileLookback", TimeSpan.FromDays(1)),
            section.GetValue("Maintenance:BatchSize", 100));
        if (maintenance.BatchSize <= 0 || maintenance.GracePeriod < TimeSpan.Zero
            || maintenance.UnplannedFileLookback <= maintenance.GracePeriod
            || retry.InitialBackoff < TimeSpan.Zero || retry.MaximumBackoff < retry.InitialBackoff
            || retry.Jitter < TimeSpan.Zero
            || executors.Values.Any(x => x.MaxAttempts <= 0 || x.Timeout <= TimeSpan.Zero))
            throw new InvalidOperationException("Invalid worker file analysis recovery settings.");
        var resultWriteRetryCount = section.GetValue("ResultWriteRetryCount", 2);
        var scanCancellationBatchSize = section.GetValue("ScanCancellationBatchSize", 100);
        if (resultWriteRetryCount < 0)
            throw new InvalidOperationException($"'{section.Path}:ResultWriteRetryCount' cannot be negative.");
        if (scanCancellationBatchSize <= 0)
            throw new InvalidOperationException($"'{section.Path}:ScanCancellationBatchSize' must be positive.");
        services.AddSingleton(new FileAnalysisWorkerSettings(
            executors, retry, maintenance, resultWriteRetryCount, scanCancellationBatchSize));
    }
}
