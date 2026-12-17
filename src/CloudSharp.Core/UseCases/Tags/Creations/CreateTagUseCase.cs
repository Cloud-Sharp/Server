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

namespace CloudSharp.Core.UseCases.Tags.Creations;

public sealed class CreateTagUseCase : IUseCase<CreateTagCommand, TagResultDto>
{
    private ISpaceRepository? SpaceRepository { get; }
    private ITagNameConflictReader? NameConflictReader { get; }
    private ITagWriter? TagWriter { get; }
    private IUnitOfWork? UnitOfWork { get; }
    private ITransactionExecutor? TransactionExecutor { get; }
    private IClock? Clock { get; }

    public CreateTagUseCase() { }

    public CreateTagUseCase(
        ISpaceRepository spaceRepository,
        ITagNameConflictReader nameConflictReader,
        ITagWriter tagWriter,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock)
    {
        SpaceRepository = spaceRepository;
        NameConflictReader = nameConflictReader;
        TagWriter = tagWriter;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
    }

    public async Task<Result<TagResultDto>> ExecuteAsync(
        CreateTagCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new CreateTagCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<TagResultDto>();
        }

        if (SpaceRepository is null || NameConflictReader is null || TagWriter is null
            || UnitOfWork is null || TransactionExecutor is null || Clock is null)
        {
            return Result.Fail<TagResultDto>(CommonError.DependencyUnavailable());
        }

        return await TransactionExecutor.ExecuteAsync(
            ct => CreateInTransactionAsync(command, ct),
            cancellationToken: cancellationToken);
    }

    private async Task<Result<TagResultDto>> CreateInTransactionAsync(
        CreateTagCommand command,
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

        var name = command.Name.Trim();
        var conflictResult = await NameConflictReader!.ExistsAsync(
            space.Id,
            name.ToUpperInvariant(),
            excludedTagId: null,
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

        var createResult = Tag.Create(space.Id, context.UserId, name, command.Color, Clock!.UtcNow, space.PublicId);
        if (createResult.IsFailed)
        {
            return Result.Fail<TagResultDto>(createResult.Errors);
        }

        var tag = createResult.Value;
        var addResult = await TagWriter!.AddAsync(tag, cancellationToken);
        if (addResult.IsFailed)
        {
            return Result.Fail<TagResultDto>(addResult.Errors);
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
}
