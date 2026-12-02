using CloudSharp.Core.UseCases.Tags.Creations;
using CloudSharp.Core.UseCases.Tags.Deletions;
using CloudSharp.Core.UseCases.Tags.Details;
using CloudSharp.Core.UseCases.Tags.Dtos;
using CloudSharp.Core.UseCases.Tags.FileTagReplacements;
using CloudSharp.Core.UseCases.Tags.Listings;
using CloudSharp.Core.UseCases.Tags.Merges;
using CloudSharp.Core.UseCases.Tags.MetadataUpdates;
using Microsoft.Extensions.DependencyInjection;

namespace CloudSharp.Api.DependencyInjection;

internal static class TagServiceCollectionExtensions
{
    internal static void AddTagServices(this IServiceCollection services)
    {
        services.AddLoggedUseCase<ListTagsQuery, TagPageDto, ListTagsUseCase>();
        services.AddLoggedUseCase<GetTagQuery, TagResultDto, GetTagUseCase>();
        services.AddLoggedUseCase<CreateTagCommand, TagResultDto, CreateTagUseCase>();
        services.AddLoggedUseCase<UpdateTagCommand, TagResultDto, UpdateTagUseCase>();
        services.AddLoggedUseCase<DeleteTagCommand, DeleteTagResultDto, DeleteTagUseCase>();
        services.AddLoggedUseCase<MergeTagsCommand, TagResultDto, MergeTagsUseCase>();
        services.AddLoggedUseCase<ReplaceFileTagsCommand, FileTagSetResultDto, ReplaceFileTagsUseCase>();
    }
}
