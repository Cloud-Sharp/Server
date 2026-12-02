using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using FluentResults;
using FluentValidation;
using ContentFile = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Domain.Tags;

/// <summary>
/// 파일과 태그의 연결. 사용자가 붙인 연결과 자동 태그(Magika 파일 유형) 연결을 구분하지 않으며, 자동으로 붙인 연결은 생성자가 없다.
/// 연결의 유일성은 유즈케이스와 저장소에서 확인한다.
/// </summary>
public sealed class FileTag
{
    private static readonly FileTagValidator Validator = new();

    public long Id { get; private set; }
    public long SpaceId { get; private set; }
    public long MountId { get; private set; }
    public long FileId { get; private set; }
    public long TagId { get; private set; }

    /// <summary>태그를 붙인 사용자다. 자동으로 붙인 연결은 null이다.</summary>
    public long? CreatedByUserId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? DeletedAt { get; private set; }

    private FileTag() { }

    /// <summary>같은 Space의 활성 Tag만 붙인다. 자동으로 붙이면 <paramref name="createdByUserId"/>는 null이다.</summary>
    public static Result<FileTag> Attach(ContentFile file, Tag tag, long? createdByUserId, DateTimeOffset now)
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

        var link = new FileTag
        {
            SpaceId = file.SpaceId,
            MountId = file.MountId,
            FileId = file.Id,
            TagId = tag.Id,
            CreatedByUserId = createdByUserId,
            CreatedAt = now,
        };
        var validation = Validator.Validate(link);
        return validation.IsValid ? Result.Ok(link) : validation.ToFailureResult<FileTag>();
    }

    public static FileTag Reconstitute(
        long id, long spaceId, long mountId, long fileId, long tagId, long? createdByUserId,
        DateTimeOffset createdAt, DateTimeOffset? deletedAt)
    {
        if (id < 0 || spaceId <= 0 || mountId <= 0 || fileId <= 0 || tagId <= 0 || createdByUserId is <= 0)
        {
            throw new ArgumentException("Invalid file tag identity or reference.");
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
}

internal sealed class FileTagValidator : AbstractValidator<FileTag>
{
    public FileTagValidator()
    {
        RuleFor(link => link.FileId).GreaterThan(0).WithErrorCode(ErrorCodes.Content.InvalidReference);
        RuleFor(link => link.TagId).GreaterThan(0).WithErrorCode(ErrorCodes.Content.InvalidReference);
        RuleFor(link => link.CreatedByUserId).GreaterThan(0).When(link => link.CreatedByUserId.HasValue)
            .WithErrorCode(ErrorCodes.Content.InvalidReference);
        RuleFor(link => link.CreatedAt).Must(now => now.Offset == TimeSpan.Zero)
            .WithErrorCode(ErrorCodes.Content.InvalidState).WithMessage("CreatedAt must be UTC.");
    }
}
