using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Files.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Files.Details;

public sealed class GetFileUseCase : IUseCase<GetFileQuery, FileResultDto>
{
    public GetFileUseCase() { }

    // 업무 구현 전 테스트에서 조회 의존성을 전달할 수 있는 진입점이다.
    internal GetFileUseCase(
        IFileReader fileReader,
        IFileAnnotationReader annotationReader,
        IMalwareScanPolicyReader scanPolicyReader)
    {
        ArgumentNullException.ThrowIfNull(fileReader);
        ArgumentNullException.ThrowIfNull(annotationReader);
        ArgumentNullException.ThrowIfNull(scanPolicyReader);
    }

    public Task<Result<FileResultDto>> ExecuteAsync(
        GetFileQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = new GetFileQueryValidator().Validate(query);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<FileResultDto>());
        }

        throw new NotImplementedException();
    }
}
