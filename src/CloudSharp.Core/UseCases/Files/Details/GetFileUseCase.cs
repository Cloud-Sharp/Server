using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Files.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Files.Details;

public sealed class GetFileUseCase : IUseCase<GetFileQuery, FileResultDto>
{
    private IFileReader? FileReader { get; }
    private IFileAnnotationReader? AnnotationReader { get; }
    private IMalwareScanPolicyReader? ScanPolicyReader { get; }

    public GetFileUseCase() { }

    public GetFileUseCase(
        IFileReader fileReader,
        IFileAnnotationReader annotationReader,
        IMalwareScanPolicyReader scanPolicyReader)
    {
        ArgumentNullException.ThrowIfNull(fileReader);
        ArgumentNullException.ThrowIfNull(annotationReader);
        ArgumentNullException.ThrowIfNull(scanPolicyReader);
        FileReader = fileReader;
        AnnotationReader = annotationReader;
        ScanPolicyReader = scanPolicyReader;
    }

    public async Task<Result<FileResultDto>> ExecuteAsync(
        GetFileQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = new GetFileQueryValidator().Validate(query);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<FileResultDto>();
        }

        if (FileReader is null || AnnotationReader is null || ScanPolicyReader is null)
        {
            return Result.Fail<FileResultDto>(CommonError.DependencyUnavailable());
        }

        var readResult = await FileReader.ReadAsync(
            query.Mount.MountId,
            query.FilePublicId,
            cancellationToken);
        if (readResult.IsFailed)
        {
            return Result.Fail<FileResultDto>(readResult.Errors);
        }

        var visibleResult = FileUseCaseSupport.RequireVisible(
            readResult.Value,
            query.Mount,
            query.FilePublicId);
        if (visibleResult.IsFailed)
        {
            return Result.Fail<FileResultDto>(visibleResult.Errors);
        }

        var snapshot = visibleResult.Value;
        return await FileUseCaseSupport.ReadResultAsync(
            query.Mount,
            snapshot,
            snapshot.ParentFolderPublicId,
            AnnotationReader,
            ScanPolicyReader,
            cancellationToken);
    }
}
