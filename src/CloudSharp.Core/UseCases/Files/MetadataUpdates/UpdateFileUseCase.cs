using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.UseCases.Files.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Files.MetadataUpdates;

public sealed class UpdateFileUseCase : IUseCase<UpdateFileCommand, FileResultDto>
{
    public UpdateFileUseCase() { }

    // 업무 구현 전 테스트에서 변경 의존성을 전달할 수 있는 진입점이다.
    internal UpdateFileUseCase(
        IContentTreeLock treeLock,
        ISpaceAuthorizationReader spaceReader,
        IFileReader fileReader,
        IFolderReader folderReader,
        IFolderAncestryReader ancestryReader,
        IContentNameConflictReader nameConflictReader,
        IFileWriter fileWriter,
        IFileAnnotationReader annotationReader,
        IMalwareScanPolicyReader scanPolicyReader,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock)
    {
        ArgumentNullException.ThrowIfNull(treeLock);
        ArgumentNullException.ThrowIfNull(spaceReader);
        ArgumentNullException.ThrowIfNull(fileReader);
        ArgumentNullException.ThrowIfNull(folderReader);
        ArgumentNullException.ThrowIfNull(ancestryReader);
        ArgumentNullException.ThrowIfNull(nameConflictReader);
        ArgumentNullException.ThrowIfNull(fileWriter);
        ArgumentNullException.ThrowIfNull(annotationReader);
        ArgumentNullException.ThrowIfNull(scanPolicyReader);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(transactionExecutor);
        ArgumentNullException.ThrowIfNull(clock);
    }

    public Task<Result<FileResultDto>> ExecuteAsync(
        UpdateFileCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new UpdateFileCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<FileResultDto>());
        }

        throw new NotImplementedException();
    }
}
