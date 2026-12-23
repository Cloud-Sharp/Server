using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases;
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
using CloudSharp.Core.UseCases.Workers.DeadLetterConfirmations;
using CloudSharp.Core.UseCases.Workers.Dtos;
using CloudSharp.Core.UseCases.Workers.LeaseRenewals;
using CloudSharp.Core.Workers;
using CloudSharp.Core.Workers.Handlers;

namespace CloudSharp.Api.DependencyInjection;

internal static class WorkerJobServiceCollectionExtensions
{
    internal static void AddWorkerJobServices(this IServiceCollection services)
    {
        services.AddScoped<IWorkerJobPipeline, WorkerJobPipeline>();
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
        services.AddFileAnalysisSettings(configuration);
        services.AddLoggedUseCase<PlanFileAnalysesCommand, PlanFileAnalysesResultDto, PlanFileAnalysesUseCase>();
        services.AddLoggedUseCase<RecoverFileAnalysesCommand, RecoverFileAnalysesResultDto, RecoverFileAnalysesUseCase>();
        services.AddLoggedUseCase<RecoverTrashOperationsCommand, RecoverTrashOperationsResultDto, RecoverTrashOperationsUseCase>();
    }
}
