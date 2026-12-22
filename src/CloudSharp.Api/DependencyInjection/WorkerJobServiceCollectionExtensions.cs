using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.UseCases.FileAnalyses;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using CloudSharp.Core.UseCases.FileAnalyses.Planning;
using CloudSharp.Core.UseCases.FileAnalyses.Recoveries;
using CloudSharp.Core.UseCases.Notifications.Dtos;
using CloudSharp.Core.UseCases.Notifications.Projections;
using CloudSharp.Core.UseCases.Trash.Dtos;
using CloudSharp.Core.UseCases.Trash.Recoveries;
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

    // 6단계에서 업무 그룹이 활성화되기 전까지 주기 실행은 시작하지 않는다.
    internal static void AddWorkerRecovery(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection("Workers:FileAnalysis");
        var executors = Enum.GetValues<FileAnalysisType>().ToDictionary(type => type, type =>
        {
            var executor = section.GetSection($"Executors:{type}");
            return new FileAnalysisExecutorSettings(executor.GetValue("SchemaVersion", 1),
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
            || executors.Values.Any(x => x.SchemaVersion <= 0 || x.MaxAttempts <= 0 || x.Timeout <= TimeSpan.Zero))
            throw new InvalidOperationException("Invalid worker file analysis recovery settings.");
        services.AddSingleton(new FileAnalysisWorkerSettings(executors, retry, maintenance,
            section.GetValue("ResultWriteRetryCount", 2), section.GetValue("ScanCancellationBatchSize", 100)));
        services.AddScoped<PlanFileAnalysesUseCase>();
        services.AddLoggedUseCase<RecoverFileAnalysesCommand, RecoverFileAnalysesResultDto, RecoverFileAnalysesUseCase>();
        services.AddLoggedUseCase<RecoverTrashOperationsCommand, RecoverTrashOperationsResultDto, RecoverTrashOperationsUseCase>();
    }
}
