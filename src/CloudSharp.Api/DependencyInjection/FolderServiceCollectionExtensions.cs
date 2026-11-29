using CloudSharp.Core.UseCases.Folders.Creations;
using CloudSharp.Core.UseCases.Folders.Details;
using CloudSharp.Core.UseCases.Folders.Dtos;
using CloudSharp.Core.UseCases.Folders.Listings;
using CloudSharp.Core.UseCases.Folders.MetadataUpdates;
using Microsoft.Extensions.DependencyInjection;

namespace CloudSharp.Api.DependencyInjection;

internal static class FolderServiceCollectionExtensions
{
    internal static void AddFolderServices(this IServiceCollection services)
    {
        services.AddLoggedUseCase<ListContentChildrenQuery, ContentChildrenPageDto, ListContentChildrenUseCase>();
        services.AddLoggedUseCase<GetFolderQuery, FolderResultDto, GetFolderUseCase>();
        services.AddLoggedUseCase<CreateFolderCommand, FolderResultDto, CreateFolderUseCase>();
        services.AddLoggedUseCase<UpdateFolderCommand, FolderResultDto, UpdateFolderUseCase>();
    }
}
