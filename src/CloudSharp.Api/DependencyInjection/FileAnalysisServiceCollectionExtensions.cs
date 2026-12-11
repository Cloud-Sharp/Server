using CloudSharp.Core.UseCases.FileAnalyses.AdminListings;
using CloudSharp.Core.UseCases.FileAnalyses.AdminRetries;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using CloudSharp.Core.UseCases.FileAnalyses.FailedListings;
using CloudSharp.Core.UseCases.FileAnalyses.Retries;
using Microsoft.Extensions.DependencyInjection;

namespace CloudSharp.Api.DependencyInjection;

internal static class FileAnalysisServiceCollectionExtensions
{
    internal static void AddFileAnalysisServices(this IServiceCollection services)
    {
        services.AddLoggedUseCase<ListFailedFileAnalysesQuery, FileAnalysisPageDto, ListFailedFileAnalysesUseCase>();
        services.AddLoggedUseCase<RetryFileAnalysisCommand, FileAnalysisDto, RetryFileAnalysisUseCase>();
        services.AddLoggedUseCase<
            ListAdminFailedFileAnalysesQuery, AdminFileAnalysisPageDto, ListAdminFailedFileAnalysesUseCase>();
        services.AddLoggedUseCase<RetryAdminFileAnalysisCommand, AdminFileAnalysisDto, RetryAdminFileAnalysisUseCase>();
    }
}
