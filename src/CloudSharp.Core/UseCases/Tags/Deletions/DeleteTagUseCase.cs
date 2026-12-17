using CloudSharp.Core.Abstractions.Persistence.Spaces;
using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.UseCases.Tags.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Tags.Deletions;

public sealed class DeleteTagUseCase : IUseCase<DeleteTagCommand, DeleteTagResultDto>
{
    private ISpaceRepository? SpaceRepository { get; }
    private ITagReader? TagReader { get; }
    private ITagWriter? TagWriter { get; }
    private IFileTagWriter? FileTagWriter { get; }
    private IUnitOfWork? UnitOfWork { get; }
    private ITransactionExecutor? TransactionExecutor { get; }
    private IClock? Clock { get; }

    public DeleteTagUseCase() { }

    public DeleteTagUseCase(
        ISpaceRepository spaceRepository,
        ITagReader tagReader,
        ITagWriter tagWriter,
        IFileTagWriter fileTagWriter,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock)
    {
        SpaceRepository = spaceRepository;
        TagReader = tagReader;
        TagWriter = tagWriter;
        FileTagWriter = fileTagWriter;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
    }

    public async Task<Result<DeleteTagResultDto>> ExecuteAsync(
        DeleteTagCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new DeleteTagCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<DeleteTagResultDto>();
        }

        if (SpaceRepository is null || TagReader is null || TagWriter is null || FileTagWriter is null
            || UnitOfWork is null || TransactionExecutor is null || Clock is null)
        {
            return Result.Fail<DeleteTagResultDto>(CommonError.DependencyUnavailable());
        }

        return await TransactionExecutor.ExecuteAsync(
            ct => DeleteInTransactionAsync(command, ct),
            cancellationToken: cancellationToken);
    }

    private async Task<Result<DeleteTagResultDto>> DeleteInTransactionAsync(
        DeleteTagCommand command,
        CancellationToken cancellationToken)
    {
        var context = command.Space;
        var spaceResult = await SpaceRepository!.FindByIdAsync(context.SpaceId, cancellationToken);
        if (spaceResult.IsFailed)
        {
            return Result.Fail<DeleteTagResultDto>(spaceResult.Errors);
        }

        var space = spaceResult.Value;
        if (space is null)
        {
            return Result.Fail<DeleteTagResultDto>(CommonError.ResourceNotFound());
        }

        if (space.Id != context.SpaceId || space.PublicId != context.SpacePublicId)
        {
            throw new InvalidOperationException("Space repository returned a different space.");
        }

        if (space.Status == SpaceStatus.Archived)
        {
            return Result.Fail<DeleteTagResultDto>(new ContentError(ErrorCodes.Space.Archived, "Space is archived."));
        }

        if (space.Status != SpaceStatus.Active)
        {
            return Result.Fail<DeleteTagResultDto>(CommonError.ResourceNotFound());
        }

        var readResult = await TagReader!.ReadForUpdateAsync(space.Id, [command.TagPublicId], cancellationToken);
        if (readResult.IsFailed)
        {
            return Result.Fail<DeleteTagResultDto>(readResult.Errors);
        }

        var tag = readResult.Value.SingleOrDefault(candidate => candidate.PublicId == command.TagPublicId);
        if (tag is null || tag.SpaceId != space.Id || tag.Status != TagStatus.Active)
        {
            return Result.Fail<DeleteTagResultDto>(CommonError.ResourceNotFound());
        }

        if (tag.Version != command.ExpectedVersion)
        {
            return Result.Fail<DeleteTagResultDto>(CommonError.PreconditionFailed());
        }

        var observedVersion = tag.Version;
        var now = Clock!.UtcNow;
        var deleteResult = tag.Delete(now, space.PublicId);
        if (deleteResult.IsFailed)
        {
            return TranslateDomainFailure<DeleteTagResultDto>(deleteResult.Errors);
        }

        var updateResult = await TagWriter!.UpdateAsync(tag, observedVersion, cancellationToken);
        if (updateResult.IsFailed)
        {
            return Result.Fail<DeleteTagResultDto>(updateResult.Errors);
        }

        var removeResult = await FileTagWriter!.RemoveByTagAsync(tag.Id, now, cancellationToken);
        if (removeResult.IsFailed)
        {
            return Result.Fail<DeleteTagResultDto>(removeResult.Errors);
        }

        var saveResult = await UnitOfWork!.SaveChangesAsync(cancellationToken);
        if (saveResult.IsFailed)
        {
            return Result.Fail<DeleteTagResultDto>(saveResult.Errors);
        }

        return Result.Ok(new DeleteTagResultDto());
    }

    private static Result<T> TranslateDomainFailure<T>(IEnumerable<IError> errors)
    {
        var materialized = errors.ToArray();
        return materialized.Any(error => HasCode(error, ErrorCodes.Content.InvalidState)
                || HasCode(error, ErrorCodes.Tag.InvalidStatus))
            ? Result.Fail<T>(CommonError.RequestConflict())
            : Result.Fail<T>(materialized);
    }

    private static bool HasCode(IError error, string code) =>
        error.Metadata.TryGetValue(CloudSharpError.ErrorCodeMetadataKey, out var value) && Equals(value, code);
}
