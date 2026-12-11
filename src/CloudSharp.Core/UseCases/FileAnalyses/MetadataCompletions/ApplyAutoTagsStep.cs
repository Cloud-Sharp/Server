using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.Abstractions.Processing;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Tags;
using FluentResults;
using ContentFile = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.UseCases.FileAnalyses.MetadataCompletions;

/// <summary>파일의 첫 METADATA 결과를 반영하는 트랜잭션에서 Magika 그룹 태그를 적용한다.</summary>
internal sealed class ApplyAutoTagsStep(
    ContentFile file,
    DateTimeOffset now,
    IFileAnalysisAutoTagReader autoTagReader,
    ITagWriter tagWriter,
    IFileTagReader fileTagReader,
    IFileTagWriter fileTagWriter,
    ITagCreatedEventWriter tagCreatedEventWriter,
    IFileTagsChangedEventWriter tagsChangedEventWriter,
    IFileWriter fileWriter,
    IFileAnalysisAutoTagColorSelector autoTagColorSelector,
    IUnitOfWork unitOfWork)
{
    internal async Task<Result> ExecuteAsync(
        long fileId,
        string magikaGroup,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fileId);
        ArgumentException.ThrowIfNullOrWhiteSpace(magikaGroup);
        if (file.Id != fileId
            || magikaGroup.Equals("inode", StringComparison.OrdinalIgnoreCase)
            || magikaGroup.Equals("unknown", StringComparison.OrdinalIgnoreCase))
        {
            return Result.Ok();
        }

        var autoTagKey = $"magika:{magikaGroup}";
        var keyed = await autoTagReader.FindByKeyForShareAsync(file.SpaceId, autoTagKey, cancellationToken);
        if (keyed.IsFailed)
        {
            return Result.Fail(keyed.Errors);
        }

        Tag? tag = keyed.Value;
        var created = false;
        if (tag is not null)
        {
            if (tag.Status != TagStatus.Active)
            {
                return Result.Ok();
            }
        }
        else
        {
            var sameName = await autoTagReader.FindActiveByNameForUpdateAsync(
                file.SpaceId, magikaGroup.Trim().ToUpperInvariant(), cancellationToken);
            if (sameName.IsFailed)
            {
                return Result.Fail(sameName.Errors);
            }

            tag = sameName.Value;
            if (tag is not null)
            {
                if (tag.AutoTagKey is not null && tag.AutoTagKey != autoTagKey)
                {
                    return Result.Ok();
                }

                var expectedVersion = tag.Version;
                var assigned = tag.AssignAutoTagKey(autoTagKey);
                if (assigned.IsFailed)
                {
                    return assigned;
                }

                var updated = await tagWriter.UpdateAsync(tag, expectedVersion, cancellationToken);
                if (updated.IsFailed)
                {
                    return updated;
                }
            }
            else
            {
                var color = autoTagColorSelector.Select(magikaGroup);
                var createdTag = Tag.CreateForAutoTag(file.SpaceId, autoTagKey, magikaGroup, color, now);
                if (createdTag.IsFailed)
                {
                    return Result.Fail(createdTag.Errors);
                }

                var added = await tagWriter.AddAsync(createdTag.Value, cancellationToken);
                if (added.IsFailed)
                {
                    return added;
                }

                var saved = await unitOfWork.SaveChangesAsync(cancellationToken);
                if (saved.IsFailed)
                {
                    return Result.Fail(saved.Errors);
                }

                var reread = await autoTagReader.FindByKeyForShareAsync(file.SpaceId, autoTagKey, cancellationToken);
                if (reread.IsFailed)
                {
                    return Result.Fail(reread.Errors);
                }

                if (reread.Value is not { Status: TagStatus.Active } savedTag)
                {
                    return Result.Fail(CommonError.DependencyUnavailable());
                }

                tag = savedTag;
                created = true;
            }
        }

        if (created)
        {
            var createdEvent = await tagCreatedEventWriter.AddAsync(tag.PublicId, cancellationToken);
            if (createdEvent.IsFailed)
            {
                return createdEvent;
            }
        }

        var links = await fileTagReader.ReadActiveAsync(fileId, cancellationToken);
        if (links.IsFailed)
        {
            return Result.Fail(links.Errors);
        }

        if (links.Value.Any(link => link.TagId == tag.Id))
        {
            return Result.Ok();
        }

        var attached = FileTag.Attach(file, tag, createdByUserId: null, now);
        if (attached.IsFailed)
        {
            return Result.Fail(attached.Errors);
        }

        var linkAdded = await fileTagWriter.AddAsync(attached.Value, cancellationToken);
        if (linkAdded.IsFailed)
        {
            return linkAdded;
        }

        var expectedFileVersion = file.Version;
        var tagsChanged = file.MarkTagsChanged(now);
        if (tagsChanged.IsFailed)
        {
            return tagsChanged;
        }

        var fileUpdated = await fileWriter.UpdateAsync(file, expectedFileVersion, cancellationToken);
        return fileUpdated.IsFailed
            ? fileUpdated
            : await tagsChangedEventWriter.AddAsync(file.PublicId, cancellationToken);
    }
}
