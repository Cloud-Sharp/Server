using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Files.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Files.AdminDetails;

public sealed class GetAdminFileUseCase : IUseCase<GetAdminFileQuery, AdminFileResultDto>
{
    private IAdminFileReader? FileReader { get; }
    private IFolderAncestryReader? AncestryReader { get; }
    private IFileAnnotationReader? AnnotationReader { get; }
    private IMalwareScanPolicyReader? ScanPolicyReader { get; }

    public GetAdminFileUseCase() { }

    public GetAdminFileUseCase(
        IAdminFileReader fileReader,
        IFolderAncestryReader ancestryReader,
        IFileAnnotationReader annotationReader,
        IMalwareScanPolicyReader scanPolicyReader)
    {
        ArgumentNullException.ThrowIfNull(fileReader);
        ArgumentNullException.ThrowIfNull(ancestryReader);
        ArgumentNullException.ThrowIfNull(annotationReader);
        ArgumentNullException.ThrowIfNull(scanPolicyReader);
        FileReader = fileReader;
        AncestryReader = ancestryReader;
        AnnotationReader = annotationReader;
        ScanPolicyReader = scanPolicyReader;
    }

    public async Task<Result<AdminFileResultDto>> ExecuteAsync(
        GetAdminFileQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = new GetAdminFileQueryValidator().Validate(query);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<AdminFileResultDto>();
        }

        if (FileReader is null || AncestryReader is null || AnnotationReader is null || ScanPolicyReader is null)
        {
            return Result.Fail<AdminFileResultDto>(CommonError.DependencyUnavailable());
        }

        var readResult = await FileReader.FindByPublicIdAsync(query.FilePublicId, cancellationToken);
        if (readResult.IsFailed)
        {
            return Result.Fail<AdminFileResultDto>(readResult.Errors);
        }

        var visibleResult = AdminFileUseCaseSupport.RequireVisible(readResult.Value, query.FilePublicId);
        if (visibleResult.IsFailed)
        {
            return Result.Fail<AdminFileResultDto>(visibleResult.Errors);
        }

        return await AdminFileUseCaseSupport.ReadResultAsync(
            visibleResult.Value,
            AncestryReader,
            AnnotationReader,
            ScanPolicyReader,
            cancellationToken);
    }
}
