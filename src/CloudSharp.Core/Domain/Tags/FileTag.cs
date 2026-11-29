using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using FluentResults;
using FluentValidation;
using ContentFile = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Domain.Tags;

/// <summary>파일과 태그의 연결 및 출처. 연결의 유일성과 자동 태그 교체 범위는 유즈케이스와 저장소에서 확인한다.</summary>
public sealed class FileTag
{
    private static readonly FileTagValidator Validator = new();

    public long Id { get; private set; }
    public long SpaceId { get; private set; }
    public long MountId { get; private set; }
    public long FileId { get; private set; }
    public long TagId { get; private set; }
    public FileTagSource Source { get; private set; }
    public long? AnalysisId { get; private set; }
    public decimal? Confidence { get; private set; }
    public string? Provider { get; private set; }
    public long? CreatedByUserId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? DeletedAt { get; private set; }

    private FileTag() { }

    public static Result<FileTag> AttachManual(ContentFile file, Tag tag, long createdByUserId, DateTimeOffset now) =>
        Attach(file, tag, new FileTag
        {
            Source = FileTagSource.Manual,
            CreatedByUserId = createdByUserId,
            CreatedAt = now,
        });

    /// <summary>호출자는 분석이 해당 파일의 완료된 AI 분석인지 확인한다.</summary>
    public static Result<FileTag> AttachAuto(
        ContentFile file, Tag tag, long analysisId, decimal confidence, string? provider, DateTimeOffset now) =>
        Attach(file, tag, new FileTag
        {
            Source = FileTagSource.Auto,
            AnalysisId = analysisId,
            Confidence = confidence,
            Provider = provider,
            CreatedAt = now,
        });

    public static FileTag Reconstitute(
        long id, long spaceId, long mountId, long fileId, long tagId, FileTagSource source, long? analysisId,
        decimal? confidence, string? provider, long? createdByUserId, DateTimeOffset createdAt, DateTimeOffset? deletedAt)
    {
        if (id < 0 || spaceId <= 0 || mountId <= 0 || fileId <= 0 || tagId <= 0)
        {
            throw new ArgumentException("Invalid file tag identity or reference.");
        }

        var hasValidSource = source switch
        {
            FileTagSource.Manual => createdByUserId is > 0 && analysisId is null && confidence is null && provider is null,
            FileTagSource.Auto => analysisId is > 0 && confidence is >= 0 and <= 1 && createdByUserId is null,
            _ => false,
        };
        if (!hasValidSource)
        {
            throw new ArgumentException("Invalid file tag source or source metadata.", nameof(source));
        }

        if (createdAt.Offset != TimeSpan.Zero
            || (deletedAt is { } deleted && (deleted.Offset != TimeSpan.Zero || deleted < createdAt)))
        {
            throw new ArgumentException("Invalid file tag timestamps.");
        }

        return new FileTag
        {
            Id = id,
            SpaceId = spaceId,
            MountId = mountId,
            FileId = fileId,
            TagId = tagId,
            Source = source,
            AnalysisId = analysisId,
            Confidence = confidence,
            Provider = provider,
            CreatedByUserId = createdByUserId,
            CreatedAt = createdAt,
            DeletedAt = deletedAt,
        };
    }

    public Result Remove(DateTimeOffset now)
    {
        if (DeletedAt.HasValue)
        {
            return Result.Fail(new ContentError(ErrorCodes.Tag.FileTagInvalid, "The file tag has already been removed."));
        }

        if (now.Offset != TimeSpan.Zero || now < CreatedAt)
        {
            return Result.Fail(new ContentError(ErrorCodes.Content.InvalidState, "Removal requires UTC now at or after CreatedAt."));
        }

        DeletedAt = now;
        return Result.Ok();
    }

    private static Result<FileTag> Attach(ContentFile file, Tag tag, FileTag link)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(tag);
        if (file.SpaceId != tag.SpaceId)
        {
            return Result.Fail<FileTag>(new ContentError(ErrorCodes.Tag.SpaceMismatch, "The file and tag must belong to the same space."));
        }

        if (tag.Status != TagStatus.Active)
        {
            return Result.Fail<FileTag>(new ContentError(ErrorCodes.Tag.InvalidStatus, "Only active tags can be attached."));
        }

        link.SpaceId = file.SpaceId;
        link.MountId = file.MountId;
        link.FileId = file.Id;
        link.TagId = tag.Id;
        var validation = Validator.Validate(link);
        return validation.IsValid ? Result.Ok(link) : validation.ToFailureResult<FileTag>();
    }
}

internal sealed class FileTagValidator : AbstractValidator<FileTag>
{
    public FileTagValidator()
    {
        RuleFor(link => link.FileId).GreaterThan(0).WithErrorCode(ErrorCodes.Content.InvalidReference);
        RuleFor(link => link.TagId).GreaterThan(0).WithErrorCode(ErrorCodes.Content.InvalidReference);
        RuleFor(link => link.CreatedAt).Must(now => now.Offset == TimeSpan.Zero)
            .WithErrorCode(ErrorCodes.Content.InvalidState).WithMessage("CreatedAt must be UTC.");

        When(link => link.Source == FileTagSource.Manual, () =>
        {
            RuleFor(link => link.CreatedByUserId).NotNull().GreaterThan(0)
                .WithErrorCode(ErrorCodes.Tag.FileTagInvalid);
        });

        When(link => link.Source == FileTagSource.Auto, () =>
        {
            RuleFor(link => link.AnalysisId).NotNull().GreaterThan(0)
                .WithErrorCode(ErrorCodes.Tag.AutoAnalysisRequired);
            RuleFor(link => link.Confidence).NotNull().InclusiveBetween(0m, 1m)
                .WithErrorCode(ErrorCodes.Tag.FileTagInvalid);
            RuleFor(link => link.Provider).MaximumLength(100).WithErrorCode(ErrorCodes.Tag.FileTagInvalid);
        });
    }
}
