using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Core.UseCases.Contents.Listings;
using Microsoft.Extensions.DependencyInjection;

namespace CloudSharp.Api.DependencyInjection;

internal static class ContentServiceCollectionExtensions
{
    internal static void AddContentServices(this IServiceCollection services)
    {
        services.AddLoggedUseCase<ListContentChildrenQuery, ContentEntryPageDto, ListContentChildrenUseCase>();
    }
}
