using CloudSharp.Core.UseCases.Files.Details;
using CloudSharp.Core.UseCases.Files.Dtos;
using CloudSharp.Core.UseCases.Files.MetadataUpdates;
using Microsoft.Extensions.DependencyInjection;

namespace CloudSharp.Api.DependencyInjection;

internal static class FileServiceCollectionExtensions
{
    internal static void AddFileServices(this IServiceCollection services)
    {
        services.AddLoggedUseCase<GetFileQuery, FileResultDto, GetFileUseCase>();
        services.AddLoggedUseCase<UpdateFileCommand, FileResultDto, UpdateFileUseCase>();
    }
}
