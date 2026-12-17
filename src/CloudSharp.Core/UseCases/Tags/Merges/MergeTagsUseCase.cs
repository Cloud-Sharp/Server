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

namespace CloudSharp.Core.UseCases.Tags.Merges;

public sealed class MergeTagsUseCase : IUseCase<MergeTagsCommand, TagResultDto>
{
    private ISpaceRepository? SpaceRepository { get; }
    private ITagReader? TagReader { get; }
    private ITagWriter? TagWriter { get; }
    private IFileTagWriter? FileTagWriter { get; }
    private IUnitOfWork? UnitOfWork { get; }
    private ITransactionExecutor? TransactionExecutor { get; }
    private IClock? Clock { get; }

    public MergeTagsUseCase() { }

    public MergeTagsUseCase(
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

    public async Task<Result<TagResultDto>> ExecuteAsync(
        MergeTagsCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new MergeTagsCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<TagResultDto>();
        }

        if (SpaceRepository is null || TagReader is null || TagWriter is null || FileTagWriter is null
            || UnitOfWork is null || TransactionExecutor is null || Clock is null)
        {
            return Result.Fail<TagResultDto>(CommonError.DependencyUnavailable());
        }

        return await TransactionExecutor.ExecuteAsync(
            ct => MergeInTransactionAsync(command, ct),
            cancellationToken: cancellationToken);
    }

    private async Task<Result<TagResultDto>> MergeInTransactionAsync(
        MergeTagsCommand command,
        CancellationToken cancellationToken)
    {
        var context = command.Space;
        var spaceResult = await SpaceRepository!.FindByIdAsync(context.SpaceId, cancellationToken);
        if (spaceResult.IsFailed)
        {
            return Result.Fail<TagResultDto>(spaceResult.Errors);
        }

        var space = spaceResult.Value;
        if (space is null)
        {
            return Result.Fail<TagResultDto>(CommonError.ResourceNotFound());
        }

        if (space.Id != context.SpaceId || space.PublicId != context.SpacePublicId)
        {
            throw new InvalidOperationException("Space repository returned a different space.");
        }

        if (space.Status == SpaceStatus.Archived)
        {
            return Result.Fail<TagResultDto>(new ContentError(ErrorCodes.Space.Archived, "Space is archived."));
        }

        if (space.Status != SpaceStatus.Active)
        {
            return Result.Fail<TagResultDto>(CommonError.ResourceNotFound());
        }

        Guid[] requestedIds = [command.TargetTagPublicId, .. command.SourceTagPublicIds];
        var readResult = await TagReader!.ReadForUpdateAsync(space.Id, requestedIds, cancellationToken);
        if (readResult.IsFailed)
        {
            return Result.Fail<TagResultDto>(readResult.Errors);
        }

        var lockedTags = readResult.Value;
        var target = lockedTags.SingleOrDefault(tag => tag.PublicId == command.TargetTagPublicId);
        if (target is null || target.SpaceId != space.Id || target.Status != TagStatus.Active)
        {
            return Result.Fail<TagResultDto>(CommonError.ResourceNotFound());
        }

        if (target.Version != command.ExpectedVersion)
        {
            return Result.Fail<TagResultDto>(CommonError.PreconditionFailed());
        }

        var sources = new List<Tag>(command.SourceTagPublicIds.Count);
        foreach (var sourcePublicId in command.SourceTagPublicIds)
        {
            var source = lockedTags.SingleOrDefault(tag => tag.PublicId == sourcePublicId);
            if (source is null || source.SpaceId != space.Id || source.Status != TagStatus.Active)
            {
                return Result.Fail<TagResultDto>(CommonError.ResourceNotFound());
            }

            sources.Add(source);
        }

        sources.Sort(static (left, right) => left.Id.CompareTo(right.Id));
        var targetObservedVersion = target.Version;
        var targetResult = ToResult(target);
        var transfersAutoTagKey = false;
        var now = Clock!.UtcNow;
        foreach (var source in sources)
        {
            var mergeLinksResult = await FileTagWriter!.MergeByTagAsync(source.Id, target.Id, now, cancellationToken);
            if (mergeLinksResult.IsFailed)
            {
                return Result.Fail<TagResultDto>(mergeLinksResult.Errors);
            }

            var movesAutoTagKey = source.AutoTagKey is not null && target.AutoTagKey is null;
            var observedVersion = source.Version;
            var mergeResult = source.MergeInto(target, now, space.PublicId);
            if (mergeResult.IsFailed)
            {
                return TranslateDomainFailure<TagResultDto>(mergeResult.Errors);
            }

            transfersAutoTagKey |= movesAutoTagKey;
            var updateResult = await TagWriter!.UpdateAsync(source, observedVersion, cancellationToken);
            if (updateResult.IsFailed)
            {
                return Result.Fail<TagResultDto>(updateResult.Errors);
            }
        }

        if (transfersAutoTagKey)
        {
            var sourceSaveResult = await UnitOfWork!.SaveChangesAsync(cancellationToken);
            if (sourceSaveResult.IsFailed)
            {
                return Result.Fail<TagResultDto>(sourceSaveResult.Errors);
            }

            var targetUpdateResult = await TagWriter!.UpdateAsync(target, targetObservedVersion, cancellationToken);
            if (targetUpdateResult.IsFailed)
            {
                return Result.Fail<TagResultDto>(targetUpdateResult.Errors);
            }
        }

        var saveResult = await UnitOfWork!.SaveChangesAsync(cancellationToken);
        if (saveResult.IsFailed)
        {
            return Result.Fail<TagResultDto>(saveResult.Errors);
        }

        return Result.Ok(targetResult);
    }

    private static TagResultDto ToResult(Tag tag) =>
        new(new TagDto(tag.PublicId, tag.Name, tag.Color, tag.Status, tag.CreatedAt, tag.UpdatedAt), tag.Version);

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
