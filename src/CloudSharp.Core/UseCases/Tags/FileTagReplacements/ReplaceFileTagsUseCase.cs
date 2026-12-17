using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Persistence.Spaces;
using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Core.UseCases.Files;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.UseCases.Tags.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Tags.FileTagReplacements;

public sealed class ReplaceFileTagsUseCase : IUseCase<ReplaceFileTagsCommand, FileTagSetResultDto>
{
    private IContentTreeLock? TreeLock { get; }
    private ISpaceAuthorizationReader? SpaceReader { get; }
    private IFileReader? FileReader { get; }
    private IFolderAncestryReader? AncestryReader { get; }
    private ITagReader? TagReader { get; }
    private IFileTagReader? FileTagReader { get; }
    private IFileTagWriter? FileTagWriter { get; }
    private IFileWriter? FileWriter { get; }
    private IFileAnnotationReader? AnnotationReader { get; }
    private IUnitOfWork? UnitOfWork { get; }
    private ITransactionExecutor? TransactionExecutor { get; }
    private IClock? Clock { get; }

    public ReplaceFileTagsUseCase() { }

    public ReplaceFileTagsUseCase(
        IContentTreeLock treeLock,
        ISpaceAuthorizationReader spaceReader,
        IFileReader fileReader,
        IFolderAncestryReader ancestryReader,
        ITagReader tagReader,
        IFileTagReader fileTagReader,
        IFileTagWriter fileTagWriter,
        IFileWriter fileWriter,
        IFileAnnotationReader annotationReader,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock)
    {
        TreeLock = treeLock;
        SpaceReader = spaceReader;
        FileReader = fileReader;
        AncestryReader = ancestryReader;
        TagReader = tagReader;
        FileTagReader = fileTagReader;
        FileTagWriter = fileTagWriter;
        FileWriter = fileWriter;
        AnnotationReader = annotationReader;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
    }

    public async Task<Result<FileTagSetResultDto>> ExecuteAsync(
        ReplaceFileTagsCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new ReplaceFileTagsCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<FileTagSetResultDto>();
        }

        if (TreeLock is null || SpaceReader is null || FileReader is null || AncestryReader is null
            || TagReader is null || FileTagReader is null || FileTagWriter is null || FileWriter is null
            || AnnotationReader is null || UnitOfWork is null || TransactionExecutor is null || Clock is null)
        {
            return Result.Fail<FileTagSetResultDto>(CommonError.DependencyUnavailable());
        }

        return await TransactionExecutor.ExecuteAsync(
            ct => ReplaceInTransactionAsync(command, ct),
            cancellationToken: cancellationToken);
    }

    private async Task<Result<FileTagSetResultDto>> ReplaceInTransactionAsync(
        ReplaceFileTagsCommand command,
        CancellationToken cancellationToken)
    {
        var scopeResult = await ContentUseCaseSupport.ConfirmActiveScopeAsync(
            TreeLock!,
            SpaceReader!,
            command.Mount,
            ContentTreeLockMode.Shared,
            cancellationToken);
        if (scopeResult.IsFailed)
        {
            return Result.Fail<FileTagSetResultDto>(scopeResult.Errors);
        }

        var fileReadResult = await FileReader!.ReadAsync(
            command.Mount.MountId,
            command.FilePublicId,
            cancellationToken);
        if (fileReadResult.IsFailed)
        {
            return Result.Fail<FileTagSetResultDto>(fileReadResult.Errors);
        }

        var visibleResult = FileUseCaseSupport.RequireVisible(
            fileReadResult.Value,
            command.Mount,
            command.FilePublicId);
        if (visibleResult.IsFailed)
        {
            return Result.Fail<FileTagSetResultDto>(visibleResult.Errors);
        }

        var file = visibleResult.Value.File;
        if (file.Version != command.ExpectedVersion)
        {
            return Result.Fail<FileTagSetResultDto>(CommonError.PreconditionFailed());
        }

        if (file.LifecycleStatus != ContentLifecycleStatus.Active)
        {
            return Result.Fail<FileTagSetResultDto>(FileUseCaseSupport.InvalidStatus());
        }

        if (file.ParentFolderId is { } parentFolderId)
        {
            var ancestryResult = await ContentUseCaseSupport.ReadAncestryAsync(
                AncestryReader!,
                command.Mount,
                parentFolderId,
                cancellationToken);
            if (ancestryResult.IsFailed)
            {
                return Result.Fail<FileTagSetResultDto>(ancestryResult.Errors);
            }

            if (ancestryResult.Value.Any(ancestor => ancestor.Status != ContentLifecycleStatus.Active))
            {
                return Result.Fail<FileTagSetResultDto>(FileUseCaseSupport.InvalidStatus());
            }
        }

        var tagsResult = await TagReader!.ReadActiveForShareAsync(
            command.Mount.Space.SpaceId,
            command.TagPublicIds,
            cancellationToken);
        if (tagsResult.IsFailed)
        {
            return Result.Fail<FileTagSetResultDto>(tagsResult.Errors);
        }

        var requestedTags = tagsResult.Value;
        if (requestedTags.Count != command.TagPublicIds.Count
            || requestedTags.Any(tag => tag.SpaceId != file.SpaceId || tag.Status != TagStatus.Active)
            || command.TagPublicIds.Any(publicId => requestedTags.All(tag => tag.PublicId != publicId)))
        {
            return Result.Fail<FileTagSetResultDto>(CommonError.ResourceNotFound());
        }

        var linksResult = await FileTagReader!.ReadActiveAsync(file.Id, cancellationToken);
        if (linksResult.IsFailed)
        {
            return Result.Fail<FileTagSetResultDto>(linksResult.Errors);
        }

        var currentLinks = linksResult.Value;
        var requestedTagIds = requestedTags.Select(tag => tag.Id).ToHashSet();
        var currentTagIds = currentLinks.Select(link => link.TagId).ToHashSet();
        if (!currentTagIds.SetEquals(requestedTagIds))
        {
            var now = Clock!.UtcNow;
            foreach (var link in currentLinks.Where(link => !requestedTagIds.Contains(link.TagId)))
            {
                var removeResult = link.Remove(now);
                if (removeResult.IsFailed)
                {
                    return TranslateDomainFailure<FileTagSetResultDto>(removeResult.Errors);
                }

                var updateResult = await FileTagWriter!.UpdateAsync(link, cancellationToken);
                if (updateResult.IsFailed)
                {
                    return TranslatePersistenceFailure<FileTagSetResultDto>(updateResult.Errors);
                }
            }

            foreach (var tag in requestedTags.Where(tag => !currentTagIds.Contains(tag.Id)))
            {
                var attachResult = FileTag.Attach(file, tag, command.Mount.Space.UserId, now);
                if (attachResult.IsFailed)
                {
                    return TranslateDomainFailure<FileTagSetResultDto>(attachResult.Errors);
                }

                var addResult = await FileTagWriter!.AddAsync(attachResult.Value, cancellationToken);
                if (addResult.IsFailed)
                {
                    return TranslatePersistenceFailure<FileTagSetResultDto>(addResult.Errors);
                }
            }

            var observedVersion = file.Version;
            var mutationResult = file.MarkTagsChanged(now,
            new(command.Mount.Space.SpacePublicId, command.Mount.MountPublicId));
            if (mutationResult.IsFailed)
            {
                return TranslateDomainFailure<FileTagSetResultDto>(mutationResult.Errors);
            }

            var fileUpdateResult = await FileWriter!.UpdateAsync(file, observedVersion, cancellationToken);
            if (fileUpdateResult.IsFailed)
            {
                return TranslatePersistenceFailure<FileTagSetResultDto>(fileUpdateResult.Errors);
            }

            var saveResult = await UnitOfWork!.SaveChangesAsync(cancellationToken);
            if (saveResult.IsFailed)
            {
                return TranslatePersistenceFailure<FileTagSetResultDto>(saveResult.Errors);
            }
        }

        var annotationsResult = await AnnotationReader!.ReadAsync([file.Id], cancellationToken);
        if (annotationsResult.IsFailed)
        {
            return Result.Fail<FileTagSetResultDto>(annotationsResult.Errors);
        }

        var annotations = FileUseCaseSupport.GetAnnotationsOrEmpty(annotationsResult.Value, file.Id);
        return Result.Ok(new FileTagSetResultDto(
            file.PublicId,
            FileUseCaseSupport.ProjectTags(annotations.Tags),
            file.Version));
    }

    private static Result<T> TranslateDomainFailure<T>(IEnumerable<IError> errors)
    {
        var materialized = errors.ToArray();
        return materialized.Any(error => HasCode(error, ErrorCodes.Content.InvalidState)
                || HasCode(error, ErrorCodes.Tag.InvalidStatus))
            ? Result.Fail<T>(CommonError.RequestConflict())
            : Result.Fail<T>(materialized);
    }

    private static Result<T> TranslatePersistenceFailure<T>(IEnumerable<IError> errors)
    {
        var materialized = errors.ToArray();
        return materialized.Any(error => HasCode(error, ErrorCodes.Tag.FileTagConflict))
            ? Result.Fail<T>(CommonError.PreconditionFailed())
            : Result.Fail<T>(materialized);
    }

    private static bool HasCode(IError error, string code) =>
        error.Metadata.TryGetValue(CloudSharpError.ErrorCodeMetadataKey, out var value) && Equals(value, code);
}
