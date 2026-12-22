using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases;
using CloudSharp.Core.UseCases.FileAnalyses;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using CloudSharp.Core.UseCases.FileAnalyses.Execution;
using CloudSharp.Core.UseCases.FileAnalyses.MalwareScanCancellations;
using CloudSharp.Core.UseCases.FileAnalyses.Planning;
using CloudSharp.Core.UseCases.FileAnalyses.Recoveries;
using CloudSharp.Core.UseCases.Notifications.Dtos;
using CloudSharp.Core.UseCases.Notifications.Projections;
using CloudSharp.Core.UseCases.Trash.Dtos;
using CloudSharp.Core.UseCases.Trash.Processing;
using CloudSharp.Core.UseCases.Trash.Recoveries;
using CloudSharp.Core.UseCases.Workers;
using CloudSharp.Core.UseCases.Workers.DeadLetterConfirmations;
using CloudSharp.Core.UseCases.Workers.Dtos;
using CloudSharp.Core.UseCases.Workers.Executions;
using CloudSharp.Core.UseCases.Workers.LeaseRenewals;

namespace CloudSharp.Api.DependencyInjection;

internal static class WorkerJobServiceCollectionExtensions
{
    internal static void AddWorkerJobServices(this IServiceCollection services)
    {
        services.AddLoggedUseCase<ExecuteWorkerJobCommand, ExecuteWorkerJobResultDto, ExecuteWorkerJobUseCase>();
        services.AddLoggedUseCase<ProjectNotificationsCommand, ProjectNotificationsResultDto, ProjectNotificationsUseCase>();
        services.AddLoggedUseCase<RenewJobLeaseCommand, RenewJobLeaseResultDto, RenewJobLeaseUseCase>();
        services.AddLoggedUseCase<ConfirmJobDeadLetterCommand, ConfirmJobDeadLetterResultDto, ConfirmJobDeadLetterUseCase>();
    }

    /// <summary><c>trash</c> 그룹의 처리기를 등록한다. 도메인 lease는 그룹의 실행 이력 점유와 같은 길이로 둔다.</summary>
    internal static void AddTrashJobs(this IServiceCollection services)
    {
        services.AddSingleton(provider => new TrashProcessingSettings(
            provider.GetRequiredService<WorkerJobSettings>().Groups[Consumers.Trash].LeaseDuration,
            provider.GetRequiredService<TrashRecoverySettings>().MaxAttempts));
        services.AddLoggedUseCase<
            ProcessTrashOperationCommand, ProcessTrashOperationResultDto, ProcessTrashOperationUseCase>();
        services.AddScoped<IJobHandler, ProcessTrashOperationJobHandler>();
    }

    /// <summary>계획·검사·메타데이터 세 그룹의 처리기를 함께 등록한다. 두 실행 그룹은 같은 FA-02를 각자 부른다.</summary>
    internal static void AddFileAnalysisJobs(this IServiceCollection services)
    {
        services.AddLoggedUseCase<
            CancelPendingMalwareScansCommand, CancelPendingMalwareScansResultDto, CancelPendingMalwareScansUseCase>();
        services.AddLoggedUseCase<ExecuteFileAnalysisCommand, ExecuteFileAnalysisResultDto, ExecuteFileAnalysisUseCase>();
        services.AddScoped<IJobHandler, PlanFileAnalysesJobHandler>();
        services.AddScoped<IJobHandler, CancelPendingMalwareScansJobHandler>();
        foreach (var group in new[] { Consumers.MalwareScan, Consumers.Metadata })
        {
            services.AddScoped<IJobHandler>(provider => new ExecuteFileAnalysisJobHandler(group,
                provider.GetRequiredService<IUseCase<ExecuteFileAnalysisCommand, ExecuteFileAnalysisResultDto>>()));
        }
    }

    /// <summary>복구 유즈케이스와 분석 설정을 등록한다. 주기 실행은 해당 그룹을 열 때 <c>WorkerHost</c>가 시작한다.</summary>
    internal static void AddWorkerRecovery(this IServiceCollection services, IConfiguration configuration)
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
        services.AddLoggedUseCase<PlanFileAnalysesCommand, PlanFileAnalysesResultDto, PlanFileAnalysesUseCase>();
        services.AddLoggedUseCase<RecoverFileAnalysesCommand, RecoverFileAnalysesResultDto, RecoverFileAnalysesUseCase>();
        services.AddLoggedUseCase<RecoverTrashOperationsCommand, RecoverTrashOperationsResultDto, RecoverTrashOperationsUseCase>();
    }
}
