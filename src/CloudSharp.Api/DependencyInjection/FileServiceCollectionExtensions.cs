using CloudSharp.Core.UseCases.Files.AdminDetails;
using CloudSharp.Core.UseCases.Files.AdminListings;
using CloudSharp.Core.UseCases.Files.Details;
using CloudSharp.Core.UseCases.Files.Dtos;
using CloudSharp.Core.UseCases.Files.MalwareReleases;
using CloudSharp.Core.UseCases.Files.MetadataUpdates;
using Microsoft.Extensions.DependencyInjection;

namespace CloudSharp.Api.DependencyInjection;

internal static class FileServiceCollectionExtensions
{
    internal static void AddFileServices(this IServiceCollection services)
    {
        services.AddLoggedUseCase<GetFileQuery, FileResultDto, GetFileUseCase>();
        services.AddLoggedUseCase<UpdateFileCommand, FileResultDto, UpdateFileUseCase>();
        services.AddLoggedUseCase<ListAdminFilesQuery, AdminFilePageDto, ListAdminFilesUseCase>();
        services.AddLoggedUseCase<GetAdminFileQuery, AdminFileResultDto, GetAdminFileUseCase>();
        services.AddLoggedUseCase<ReleaseFileMalwareCommand, AdminFileResultDto, ReleaseFileMalwareUseCase>();
    }
}
