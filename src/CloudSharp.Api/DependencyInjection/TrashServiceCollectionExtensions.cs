using CloudSharp.Core.UseCases.Trash.AdminRetries;
using CloudSharp.Core.UseCases.Trash.Details;
using CloudSharp.Core.UseCases.Trash.Dtos;
using CloudSharp.Core.UseCases.Trash.FailedListings;
using CloudSharp.Core.UseCases.Trash.Listings;
using CloudSharp.Core.UseCases.Trash.PurgeRequests;
using CloudSharp.Core.UseCases.Trash.RestoreRequests;
using CloudSharp.Core.UseCases.Trash.TrashRequests;
using Microsoft.Extensions.DependencyInjection;

namespace CloudSharp.Api.DependencyInjection;

internal static class TrashServiceCollectionExtensions
{
    internal static void AddTrashServices(this IServiceCollection services)
    {
        services.AddLoggedUseCase<ListTrashQuery, TrashPageDto, ListTrashUseCase>();
        services.AddLoggedUseCase<RequestTrashCommand, TrashOperationDto, RequestTrashUseCase>();
        services.AddLoggedUseCase<RequestRestoreCommand, TrashOperationDto, RequestRestoreUseCase>();
        services.AddLoggedUseCase<RequestPurgeCommand, TrashOperationDto, RequestPurgeUseCase>();
        services.AddLoggedUseCase<GetTrashOperationQuery, TrashOperationDto, GetTrashOperationUseCase>();
        services.AddLoggedUseCase<
            ListFailedTrashOperationsQuery, AdminTrashOperationPageDto, ListFailedTrashOperationsUseCase>();
        services.AddLoggedUseCase<RetryTrashOperationCommand, TrashOperationDto, RetryTrashOperationUseCase>();
    }
}
