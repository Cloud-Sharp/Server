using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.Tags.Event;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using FluentResults;
using FluentValidation;

namespace CloudSharp.Core.Domain.Tags;

/// <summary>Space에서 공유하는 태그 정의. 활성 이름과 자동 태그 키의 유일성은 저장소에서 보장한다.</summary>
public sealed class Tag : AggregateRoot
{
    private static readonly TagCreateValidator CreateValidator = new();
    private static readonly TagNameValidator NameValidator = new();
    private static readonly TagColorValidator ColorValidator = new();
    private static readonly TagAutoTagKeyValidator AutoTagKeyValidator = new();

    public long Id { get; private set; }
    public Guid PublicId { get; private set; }
    public long SpaceId { get; private set; }

    /// <summary>Tag를 만든 사용자다. 자동 태그로 시스템이 만든 Tag는 null이다.</summary>
    public long? CreatedByUserId { get; private set; }

    /// <summary>
    /// 자동 태그가 이 Tag를 찾는 키다(예: <c>magika:image</c>). 사용자 Tag는 null이며, 삭제된 Tag에 남은 키는 그 그룹의 자동 태그를 끈다.
    /// 응답에 나오지 않으므로 키를 붙이거나 옮겨도 버전과 UpdatedAt은 그대로다.
    /// </summary>
    public string? AutoTagKey { get; private set; }

    public string Name { get; private set; } = null!;
    public string NormalizedName { get; private set; } = null!;
    public string Color { get; private set; } = null!;
    public TagStatus Status { get; private set; }
    public long Version { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? DeletedAt { get; private set; }

    private Tag() { }

    private bool IsActive => Status == TagStatus.Active;

    /// <summary>사용자가 만드는 Tag다. 자동 태그 키는 없다.</summary>
    public static Result<Tag> Create(long spaceId, long createdByUserId, string? name, string? color, DateTimeOffset now, Guid spacePublicId = default)
        => CreateNew(spaceId, createdByUserId, autoTagKey: null, name, color, now, spacePublicId);

    /// <summary>자동 태그를 위해 시스템이 만드는 Tag다. 생성자가 없고 자동 태그 키를 반드시 가진다.</summary>
    public static Result<Tag> CreateForAutoTag(
        long spaceId, string? autoTagKey, string? name, string? color, DateTimeOffset now, Guid spacePublicId = default)
        => CreateNew(spaceId, createdByUserId: null, autoTagKey ?? string.Empty, name, color, now, spacePublicId);

    public static Tag Reconstitute(
        long id, Guid publicId, long spaceId, long? createdByUserId, string? autoTagKey, string name,
        string normalizedName, string color, TagStatus status, long version, DateTimeOffset createdAt,
        DateTimeOffset updatedAt, DateTimeOffset? deletedAt)
    {
        if (id < 0 || publicId == Guid.Empty || spaceId <= 0 || createdByUserId is <= 0 || version < 1)
        {
            throw new ArgumentException("Invalid tag identity, reference or version.");
        }

        if (autoTagKey is not null && !AutoTagKeyValidator.Validate(autoTagKey).IsValid)
        {
            throw new ArgumentException("Invalid auto tag key.", nameof(autoTagKey));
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
            AutoTagKey = autoTagKey,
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

    public Result Rename(string? name, DateTimeOffset now, Guid spacePublicId = default)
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
        }, () => new TagUpdated(PublicId, Version, spacePublicId, now), hasChange: Name != newName);
    }

    public Result ChangeColor(string? color, DateTimeOffset now, Guid spacePublicId = default)
    {
        var newColor = color ?? string.Empty;
        var validation = ColorValidator.Validate(newColor);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult();
        }

        return ApplyChange(now, () => Color = newColor,
            () => new TagUpdated(PublicId, Version, spacePublicId, now), hasChange: Color != newColor);
    }

    /// <summary>이름과 색상을 함께 검증하고, 실제로 바뀌면 버전을 한 번만 올린다. null로 넘긴 값은 유지한다.</summary>
    public Result UpdateNameAndColor(string? name, string? color, DateTimeOffset now, Guid spacePublicId = default)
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
        }, () => new TagUpdated(PublicId, Version, spacePublicId, now),
            hasChange: newName != Name || newColor != Color);
    }

    /// <summary>
    /// 자동 태그가 같은 이름의 기존 Tag를 쓰도록 키를 붙인다. 같은 키가 이미 있으면 그대로 성공한다.
    /// 키는 응답에 나오지 않으므로 버전과 UpdatedAt은 바꾸지 않는다.
    /// </summary>
    public Result AssignAutoTagKey(string? autoTagKey)
    {
        var key = autoTagKey ?? string.Empty;
        var validation = AutoTagKeyValidator.Validate(key);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult();
        }

        if (!IsActive)
        {
            return Result.Fail(new ContentError(ErrorCodes.Tag.InvalidStatus, "Operation requires an active tag."));
        }

        if (AutoTagKey == key)
        {
            return Result.Ok();
        }

        if (AutoTagKey is not null)
        {
            return Result.Fail(new ContentError(
                ErrorCodes.Content.InvalidState, "The tag already has another auto tag key."));
        }

        AutoTagKey = key;
        return Result.Ok();
    }

    /// <summary>Tag를 삭제한다. 자동 태그 키는 남아 그 그룹의 자동 태그를 끈다.</summary>
    public Result Delete(DateTimeOffset now, Guid spacePublicId = default) =>
        ApplyChange(now, () => MarkDeleted(now), () => new TagDeleted(PublicId, Version, spacePublicId, now));

    /// <summary>
    /// 같은 Space의 다른 활성 Tag로 병합하며 이 Tag를 삭제한다. 대상에 자동 태그 키가 없으면 이 Tag의 키를 대상으로 옮기고,
    /// 대상에 키가 있으면 이 Tag의 키를 남겨 그 그룹의 자동 태그를 끈다. 대상의 버전과 UpdatedAt은 바뀌지 않는다.
    /// 파일 연결의 이동은 유즈케이스가 저장소로 처리한다.
    /// </summary>
    public Result MergeInto(Tag target, DateTimeOffset now, Guid spacePublicId = default)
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

        if (!target.IsActive)
        {
            return Result.Fail(new ContentError(ErrorCodes.Tag.InvalidStatus, "The merge target must be an active tag."));
        }

        var movesAutoTagKey = AutoTagKey is not null && target.AutoTagKey is null;
        return ApplyChange(now, () =>
        {
            MarkDeleted(now);
            if (movesAutoTagKey)
            {
                target.AutoTagKey = AutoTagKey;
                AutoTagKey = null;
            }
        }, () => new TagsMerged(PublicId, Version, spacePublicId, target.PublicId, now));
    }

    private static Result<Tag> CreateNew(
        long spaceId, long? createdByUserId, string? autoTagKey, string? name, string? color, DateTimeOffset now, Guid spacePublicId)
    {
        var tag = new Tag
        {
            SpaceId = spaceId,
            CreatedByUserId = createdByUserId,
            AutoTagKey = autoTagKey,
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
        tag.Raise(new TagCreated(tag.PublicId, tag.Version, spacePublicId, now));
        return Result.Ok(tag);
    }

    private void MarkDeleted(DateTimeOffset now)
    {
        Status = TagStatus.Deleted;
        DeletedAt = now;
    }

    private Result ApplyChange(DateTimeOffset now, Action change, Func<IDomainEvent> createEvent, bool hasChange = true)
    {
        if (!IsActive)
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
        Raise(createEvent());
        return Result.Ok();
    }
}

internal sealed class TagCreateValidator : AbstractValidator<Tag>
{
    public TagCreateValidator()
    {
        RuleFor(tag => tag.SpaceId).GreaterThan(0).WithErrorCode(ErrorCodes.Content.InvalidReference);
        RuleFor(tag => tag.CreatedByUserId).GreaterThan(0).When(tag => tag.CreatedByUserId.HasValue)
            .WithErrorCode(ErrorCodes.Content.InvalidReference);
        RuleFor(tag => tag.AutoTagKey!).SetValidator(new TagAutoTagKeyValidator()).When(tag => tag.AutoTagKey is not null);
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

/// <summary>자동 태그 키는 <c>출처:값</c> 형식의 소문자 키다(예: <c>magika:image</c>).</summary>
internal sealed class TagAutoTagKeyValidator : AbstractValidator<string>
{
    public TagAutoTagKeyValidator()
    {
        RuleFor(key => key)
            .MaximumLength(64).WithErrorCode(ErrorCodes.Tag.AutoTagKeyInvalid)
            .WithMessage("Auto tag key must be at most 64 characters.")
            .Matches(@"\A[a-z0-9]+:[a-z0-9_-]+\z").WithErrorCode(ErrorCodes.Tag.AutoTagKeyInvalid)
            .WithMessage("Auto tag key must be a lowercase 'source:value' key.");
    }
}
