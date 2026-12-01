using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using FluentResults;
using FluentValidation;

namespace CloudSharp.Core.Domain.Tags;

/// <summary>Space에서 공유하는 태그 정의. 활성 이름의 유일성은 저장소에서 보장한다.</summary>
public sealed class Tag
{
    private static readonly TagCreateValidator CreateValidator = new();
    private static readonly TagNameValidator NameValidator = new();
    private static readonly TagColorValidator ColorValidator = new();

    public long Id { get; private set; }
    public Guid PublicId { get; private set; }
    public long SpaceId { get; private set; }
    public long CreatedByUserId { get; private set; }
    public string Name { get; private set; } = null!;
    public string NormalizedName { get; private set; } = null!;
    public string Color { get; private set; } = null!;
    public TagStatus Status { get; private set; }
    public long Version { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? DeletedAt { get; private set; }

    private Tag() { }

    public static Result<Tag> Create(long spaceId, long createdByUserId, string? name, string? color, DateTimeOffset now)
    {
        var tag = new Tag
        {
            SpaceId = spaceId,
            CreatedByUserId = createdByUserId,
            Name = name?.Trim() ?? string.Empty,
            Color = color ?? string.Empty,
            Status = TagStatus.Active,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };

        var validation = CreateValidator.Validate(tag);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<Tag>();
        }

        tag.PublicId = Guid.CreateVersion7();
        tag.NormalizedName = tag.Name.ToUpperInvariant();
        return Result.Ok(tag);
    }

    public static Tag Reconstitute(
        long id, Guid publicId, long spaceId, long createdByUserId, string name, string normalizedName,
        string color, TagStatus status, long version, DateTimeOffset createdAt, DateTimeOffset updatedAt,
        DateTimeOffset? deletedAt)
    {
        if (id < 0 || publicId == Guid.Empty || spaceId <= 0 || createdByUserId <= 0 || version < 1)
        {
            throw new ArgumentException("Invalid tag identity, reference or version.");
        }

        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(normalizedName)
            || color is null || !ColorValidator.Validate(color).IsValid)
        {
            throw new ArgumentException("Invalid tag names or color.");
        }

        if (!Enum.IsDefined(status) || (status == TagStatus.Deleted) != deletedAt.HasValue)
        {
            throw new ArgumentException("Invalid tag state.", nameof(status));
        }

        if (createdAt.Offset != TimeSpan.Zero || updatedAt.Offset != TimeSpan.Zero || updatedAt < createdAt
            || (deletedAt is { } deleted && (deleted.Offset != TimeSpan.Zero || deleted < createdAt || deleted > updatedAt)))
        {
            throw new ArgumentException("Invalid tag timestamps.");
        }

        return new Tag
        {
            Id = id,
            PublicId = publicId,
            SpaceId = spaceId,
            CreatedByUserId = createdByUserId,
            Name = name,
            NormalizedName = normalizedName,
            Color = color,
            Status = status,
            Version = version,
            CreatedAt = createdAt,
            UpdatedAt = updatedAt,
            DeletedAt = deletedAt,
        };
    }

    public Result Rename(string? name, DateTimeOffset now)
    {
        var newName = name?.Trim() ?? string.Empty;
        var validation = NameValidator.Validate(newName);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult();
        }

        return ApplyChange(now, () =>
        {
            Name = newName;
            NormalizedName = newName.ToUpperInvariant();
        }, hasChange: Name != newName);
    }

    public Result ChangeColor(string? color, DateTimeOffset now)
    {
        var newColor = color ?? string.Empty;
        var validation = ColorValidator.Validate(newColor);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult();
        }

        return ApplyChange(now, () => Color = newColor, hasChange: Color != newColor);
    }

    /// <summary>이름과 색상을 함께 검증하고, 실제로 바뀌면 버전을 한 번만 올린다. null로 넘긴 값은 유지한다.</summary>
    public Result UpdateNameAndColor(string? name, string? color, DateTimeOffset now)
    {
        var newName = Name;
        if (name is not null)
        {
            newName = name.Trim();
            var nameValidation = NameValidator.Validate(newName);
            if (!nameValidation.IsValid)
            {
                return nameValidation.ToFailureResult();
            }
        }

        var newColor = Color;
        if (color is not null)
        {
            newColor = color;
            var colorValidation = ColorValidator.Validate(newColor);
            if (!colorValidation.IsValid)
            {
                return colorValidation.ToFailureResult();
            }
        }

        return ApplyChange(now, () =>
        {
            Name = newName;
            NormalizedName = newName.ToUpperInvariant();
            Color = newColor;
        }, hasChange: newName != Name || newColor != Color);
    }

    public Result Delete(DateTimeOffset now) => ApplyChange(now, () =>
    {
        Status = TagStatus.Deleted;
        DeletedAt = now;
    });

    /// <summary>
    /// 같은 Space의 다른 활성 Tag로 병합하며 이 Tag를 삭제한다. 파일 연결의 이동은 유즈케이스가 저장소로 처리한다.
    /// </summary>
    public Result MergeInto(Tag target, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.PublicId == PublicId)
        {
            return Result.Fail(new ContentError(ErrorCodes.Content.InvalidReference, "A tag cannot be merged into itself."));
        }

        if (target.SpaceId != SpaceId)
        {
            return Result.Fail(new ContentError(ErrorCodes.Tag.SpaceMismatch, "Tags can only be merged within the same space."));
        }

        if (target.Status != TagStatus.Active)
        {
            return Result.Fail(new ContentError(ErrorCodes.Tag.InvalidStatus, "The merge target must be an active tag."));
        }

        return Delete(now);
    }

    private Result ApplyChange(DateTimeOffset now, Action change, bool hasChange = true)
    {
        if (Status != TagStatus.Active)
        {
            return Result.Fail(new ContentError(ErrorCodes.Tag.InvalidStatus, "Operation requires an active tag."));
        }

        if (now.Offset != TimeSpan.Zero || now < UpdatedAt)
        {
            return Result.Fail(new ContentError(ErrorCodes.Content.InvalidState, "Operation requires UTC now at or after UpdatedAt."));
        }

        if (!hasChange)
        {
            return Result.Ok();
        }

        if (Version == long.MaxValue)
        {
            return Result.Fail(new ContentError(ErrorCodes.Content.InvalidState, "Tag version cannot be advanced further."));
        }

        change();
        Version++;
        UpdatedAt = now;
        return Result.Ok();
    }
}

internal sealed class TagCreateValidator : AbstractValidator<Tag>
{
    public TagCreateValidator()
    {
        RuleFor(tag => tag.SpaceId).GreaterThan(0).WithErrorCode(ErrorCodes.Content.InvalidReference);
        RuleFor(tag => tag.CreatedByUserId).GreaterThan(0).WithErrorCode(ErrorCodes.Content.InvalidReference);
        RuleFor(tag => tag.Name).SetValidator(new TagNameValidator());
        RuleFor(tag => tag.Color).SetValidator(new TagColorValidator());
        RuleFor(tag => tag.CreatedAt).Must(now => now.Offset == TimeSpan.Zero)
            .WithErrorCode(ErrorCodes.Content.InvalidState).WithMessage("CreatedAt must be UTC.");
    }
}

internal sealed class TagNameValidator : AbstractValidator<string>
{
    public TagNameValidator()
    {
        RuleFor(name => name)
            .NotEmpty().WithErrorCode(ErrorCodes.Tag.NameInvalid)
            .MaximumLength(30).WithErrorCode(ErrorCodes.Tag.NameInvalid);
    }
}

internal sealed class TagColorValidator : AbstractValidator<string>
{
    public TagColorValidator()
    {
        RuleFor(color => color)
            .Matches(@"\A#[0-9a-fA-F]{6}\z").WithErrorCode(ErrorCodes.Tag.InvalidColor)
            .WithMessage("Tag color must be a #RRGGBB hex value.");
    }
}
