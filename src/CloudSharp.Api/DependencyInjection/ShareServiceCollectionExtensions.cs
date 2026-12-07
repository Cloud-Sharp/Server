using Microsoft.Extensions.DependencyInjection;
using CloudSharp.Core.UseCases.Shares.Activations;
using CloudSharp.Core.UseCases.Shares.Browsing;
using CloudSharp.Core.UseCases.Shares.Creations;
using CloudSharp.Core.UseCases.Shares.Details;
using CloudSharp.Core.UseCases.Shares.Disables;
using CloudSharp.Core.UseCases.Shares.DownloadGrants;
using CloudSharp.Core.UseCases.Shares.Dtos;
using CloudSharp.Core.UseCases.Shares.Listings;
using CloudSharp.Core.UseCases.Shares.PolicyUpdates;
using CloudSharp.Core.UseCases.Shares.Revocations;
using CloudSharp.Core.UseCases.Shares.Verifications;

namespace CloudSharp.Api.DependencyInjection;

internal static class ShareServiceCollectionExtensions
{
    internal static void AddShareServices(this IServiceCollection services)
    {
        services.AddLoggedUseCase<ListShareLinksQuery, ShareLinkPageDto, ListShareLinksUseCase>();
        services.AddLoggedUseCase<CreateShareLinkCommand, CreateShareLinkResultDto, CreateShareLinkUseCase>();
        services.AddLoggedUseCase<GetShareLinkQuery, ShareLinkResultDto, GetShareLinkUseCase>();
        services.AddLoggedUseCase<UpdateShareLinkCommand, ShareLinkResultDto, UpdateShareLinkUseCase>();
        services.AddLoggedUseCase<DisableShareLinkCommand, ShareLinkResultDto, DisableShareLinkUseCase>();
        services.AddLoggedUseCase<ActivateShareLinkCommand, ShareLinkResultDto, ActivateShareLinkUseCase>();
        services.AddLoggedUseCase<RevokeShareLinkCommand, RevokeShareLinkResultDto, RevokeShareLinkUseCase>();
        services.AddLoggedUseCase<VerifyShareLinkQuery, PublicShareDto, VerifyShareLinkUseCase>();
        services.AddLoggedUseCase<BrowseShareLinkQuery, PublicShareFolderPageDto, BrowseShareLinkUseCase>();
        services.AddLoggedUseCase<IssueShareDownloadGrantCommand, ShareDownloadGrantDto, IssueShareDownloadGrantUseCase>();
    }
}
