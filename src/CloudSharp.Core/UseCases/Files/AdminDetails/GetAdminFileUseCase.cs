using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Files.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Files.AdminDetails;

public sealed class GetAdminFileUseCase : IUseCase<GetAdminFileQuery, AdminFileResultDto>
{
    private IAdminFileReader FileReader { get; } = null!;
    private IFolderAncestryReader AncestryReader { get; } = null!;
    private IFileAnnotationReader AnnotationReader { get; } = null!;
    private IMalwareScanPolicyReader ScanPolicyReader { get; } = null!;

    public GetAdminFileUseCase() { }

    internal GetAdminFileUseCase(
        IAdminFileReader fileReader,
        IFolderAncestryReader ancestryReader,
        IFileAnnotationReader annotationReader,
        IMalwareScanPolicyReader scanPolicyReader)
    {
        FileReader = fileReader;
        AncestryReader = ancestryReader;
        AnnotationReader = annotationReader;
        ScanPolicyReader = scanPolicyReader;
    }

    public Task<Result<AdminFileResultDto>> ExecuteAsync(
        GetAdminFileQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = new GetAdminFileQueryValidator().Validate(query);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<AdminFileResultDto>());
        }

        throw new NotImplementedException();
    }
}
