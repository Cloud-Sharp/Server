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

namespace CloudSharp.Core.UseCases.Tags.MetadataUpdates;

public sealed class UpdateTagUseCase : IUseCase<UpdateTagCommand, TagResultDto>
{
    private ISpaceRepository? SpaceRepository { get; }
    private ITagReader? TagReader { get; }
    private ITagNameConflictReader? NameConflictReader { get; }
    private ITagWriter? TagWriter { get; }
    private IUnitOfWork? UnitOfWork { get; }
    private ITransactionExecutor? TransactionExecutor { get; }
    private IClock? Clock { get; }

    public UpdateTagUseCase() { }

    public UpdateTagUseCase(
        ISpaceRepository spaceRepository,
        ITagReader tagReader,
        ITagNameConflictReader nameConflictReader,
        ITagWriter tagWriter,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock)
    {
        SpaceRepository = spaceRepository;
        TagReader = tagReader;
        NameConflictReader = nameConflictReader;
        TagWriter = tagWriter;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
    }

    public async Task<Result<TagResultDto>> ExecuteAsync(
        UpdateTagCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new UpdateTagCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<TagResultDto>();
        }

        if (SpaceRepository is null || TagReader is null || NameConflictReader is null || TagWriter is null
            || UnitOfWork is null || TransactionExecutor is null || Clock is null)
        {
            return Result.Fail<TagResultDto>(CommonError.DependencyUnavailable());
        }

        return await TransactionExecutor.ExecuteAsync(
            ct => UpdateInTransactionAsync(command, ct),
            cancellationToken: cancellationToken);
    }

    private async Task<Result<TagResultDto>> UpdateInTransactionAsync(
        UpdateTagCommand command,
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

        var readResult = await TagReader!.ReadForUpdateAsync(space.Id, [command.TagPublicId], cancellationToken);
        if (readResult.IsFailed)
        {
            return Result.Fail<TagResultDto>(readResult.Errors);
        }

        var tag = readResult.Value.SingleOrDefault(candidate => candidate.PublicId == command.TagPublicId);
        if (tag is null || tag.SpaceId != space.Id || tag.Status != TagStatus.Active)
        {
            return Result.Fail<TagResultDto>(CommonError.ResourceNotFound());
        }

        if (tag.Version != command.ExpectedVersion)
        {
            return Result.Fail<TagResultDto>(CommonError.PreconditionFailed());
        }

        var finalName = command.Name?.Trim() ?? tag.Name;
        var finalColor = command.Color ?? tag.Color;
        if (finalName == tag.Name && finalColor == tag.Color)
        {
            return Result.Ok(ToResult(tag));
        }

        if (finalName != tag.Name)
        {
            var conflictResult = await NameConflictReader!.ExistsAsync(
                space.Id,
                finalName.ToUpperInvariant(),
                tag.Id,
                cancellationToken);
            if (conflictResult.IsFailed)
            {
                return Result.Fail<TagResultDto>(conflictResult.Errors);
            }

            if (conflictResult.Value)
            {
                return Result.Fail<TagResultDto>(new ContentError(
                    ErrorCodes.Tag.NameConflict, "An active tag with this name already exists in the space."));
            }
        }

        var observedVersion = tag.Version;
        var mutationResult = tag.UpdateNameAndColor(command.Name, command.Color, Clock!.UtcNow, space.PublicId);
        if (mutationResult.IsFailed)
        {
            return TranslateDomainFailure<TagResultDto>(mutationResult.Errors);
        }

        var updateResult = await TagWriter!.UpdateAsync(tag, observedVersion, cancellationToken);
        if (updateResult.IsFailed)
        {
            return Result.Fail<TagResultDto>(updateResult.Errors);
        }

        var saveResult = await UnitOfWork!.SaveChangesAsync(cancellationToken);
        if (saveResult.IsFailed)
        {
            return Result.Fail<TagResultDto>(saveResult.Errors);
        }

        return Result.Ok(ToResult(tag));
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
