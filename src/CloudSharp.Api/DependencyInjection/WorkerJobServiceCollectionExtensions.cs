using CloudSharp.Core.UseCases.Notifications.Dtos;
using CloudSharp.Core.UseCases.Notifications.Projections;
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
}
