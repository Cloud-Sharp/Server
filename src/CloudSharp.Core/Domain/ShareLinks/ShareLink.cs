using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.ShareLinks.Event;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Tokens;
using FluentResults;

namespace CloudSharp.Core.Domain.ShareLinks;

public sealed class ShareLink : AggregateRoot
{
    public ContentLocation Location { get; private init; }
    public long Id { get; private init; }
    public Guid PublicId { get; private init; }
    public long SpaceId => Target.SpaceId;
    public long MountId => Target.MountId;
    public long CreatedByUserId { get; private init; }
    public TokenHash TokenHash { get; private init; } = null!;
    public ShareLinkTarget Target { get; private init; } = null!;
    public ShareLinkStatus Status { get; private set; }

    public ShareLinkPolicy Policy { get; private set; } = new();
    public string? Title => Policy.Title;
    public DateTimeOffset? ExpiresAt => Policy.ExpiresAt;
    public bool AllowPreview => Policy.AllowPreview;
    public bool AllowDownload => Policy.AllowDownload;
    public long? MaxDownloadCount => Policy.MaxDownloadCount;
    public string? PasswordHash { get; private set; }

    public long DownloadAttemptCount { get; private init; }
    public long DownloadCompletedCount { get; private init; }
    public DateTimeOffset? LastAccessedAt { get; private init; }
    public long Version { get; private set; }
    public DateTimeOffset CreatedAt { get; private init; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? DisabledAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }

    private ShareLink() { }

    public static Result<ShareLink> Create(
        long spaceId,
        long mountId,
        long createdByUserId,
        TokenHash tokenHash,
        ShareLinkTarget target,
        ShareLinkPolicy policy,
        string? passwordHash,
        DateTimeOffset now,
        ContentLocation location = default)
    {
        if (target is null || target.SpaceId != spaceId || target.MountId != mountId)
        {
            return Result.Fail<ShareLink>(ShareLinkError.InvalidTarget());
        }

        if (createdByUserId <= 0 || tokenHash is null || now.Offset != TimeSpan.Zero)
        {
            return Result.Fail<ShareLink>(ShareLinkError.InvalidState("Invalid share link creator, token hash or creation time."));
        }

        policy = policy with { Title = policy.Title?.Trim() };
        var validation = ValidatePolicy(policy, passwordHash, now);
        if (validation.IsFailed)
        {
            return validation.ToResult<ShareLink>();
        }

        var link = new ShareLink
        {
            Location = location,
            PublicId = Guid.CreateVersion7(),
            CreatedByUserId = createdByUserId,
            TokenHash = tokenHash,
            Target = target,
            Status = ShareLinkStatus.Active,
            Policy = policy,
            PasswordHash = passwordHash,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };
        link.Raise(new ShareLinkCreated(link.PublicId, link.Version, location.SpacePublicId, location.MountPublicId, now));
        return Result.Ok(link);
    }

    public static ShareLink Reconstitute(
        long id,
        Guid publicId,
        long spaceId,
        long mountId,
        long createdByUserId,
        TokenHash tokenHash,
        ShareLinkTarget target,
        ShareLinkStatus status,
        ShareLinkPolicy policy,
        string? passwordHash,
        long downloadAttemptCount,
        long downloadCompletedCount,
        DateTimeOffset? lastAccessedAt,
        long version,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt,
        DateTimeOffset? disabledAt,
        DateTimeOffset? revokedAt,
        ContentLocation location = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(id);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(createdByUserId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(version);
        ArgumentNullException.ThrowIfNull(tokenHash);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(policy);

        if (publicId == Guid.Empty || !Enum.IsDefined(status))
        {
            throw new ArgumentException("Invalid share link public id or status.");
        }

        if (target.SpaceId != spaceId || target.MountId != mountId)
        {
            throw new ArgumentException("Target must belong to the share link's Space and Mount.", nameof(target));
        }

        if (ValidatePolicy(policy, passwordHash, createdAt).IsFailed)
        {
            throw new ArgumentException("Invalid persisted share link policy.", nameof(policy));
        }

        if (downloadAttemptCount < 0 || downloadCompletedCount < 0 ||
            downloadCompletedCount > downloadAttemptCount || downloadCompletedCount > policy.MaxDownloadCount)
        {
            throw new ArgumentException("Invalid persisted download counters.");
        }

        if (createdAt.Offset != TimeSpan.Zero || updatedAt.Offset != TimeSpan.Zero || updatedAt < createdAt)
        {
            throw new ArgumentException("Invalid share link creation or update time.");
        }

        ValidateSnapshotTimestamp(disabledAt, nameof(disabledAt), createdAt, updatedAt);
        ValidateSnapshotTimestamp(revokedAt, nameof(revokedAt), createdAt, updatedAt);
        ValidateSnapshotTimestamp(lastAccessedAt, nameof(lastAccessedAt), createdAt, upperBound: null);

        if ((status == ShareLinkStatus.Disabled && disabledAt is null) ||
            (status == ShareLinkStatus.Active && disabledAt is not null) ||
            ((status == ShareLinkStatus.Revoked) != revokedAt.HasValue) ||
            (status == ShareLinkStatus.Expired && (policy.ExpiresAt is null || policy.ExpiresAt > updatedAt)))
        {
            throw new ArgumentException("Persisted share link timestamps do not match its status.", nameof(status));
        }

        return new ShareLink
        {
            Id = id,
            Location = location,
            PublicId = publicId,
            CreatedByUserId = createdByUserId,
            TokenHash = tokenHash,
            Target = target,
            Status = status,
            Policy = policy,
            PasswordHash = passwordHash,
            DownloadAttemptCount = downloadAttemptCount,
            DownloadCompletedCount = downloadCompletedCount,
            LastAccessedAt = lastAccessedAt,
            Version = version,
            CreatedAt = createdAt,
            UpdatedAt = updatedAt,
            DisabledAt = disabledAt,
            RevokedAt = revokedAt,
        };
    }

    public ShareLinkStatus GetEffectiveStatus(DateTimeOffset now) =>
        Status is ShareLinkStatus.Active or ShareLinkStatus.Disabled && now >= ExpiresAt
            ? ShareLinkStatus.Expired
            : Status;

    public bool CanBrowse(DateTimeOffset now) =>
        GetEffectiveStatus(now) == ShareLinkStatus.Active && Target.Type == ShareLinkTargetType.Folder;

    public bool CanPreview(DateTimeOffset now) =>
        GetEffectiveStatus(now) == ShareLinkStatus.Active && AllowPreview;

    public bool CanDownload(DateTimeOffset now) =>
        GetEffectiveStatus(now) == ShareLinkStatus.Active && AllowDownload &&
        (MaxDownloadCount is null || DownloadCompletedCount < MaxDownloadCount);

    /// <summary>Applies the resolved policy and an optional password replacement or removal.</summary>
    public Result UpdatePolicy(
        ShareLinkPolicy policy,
        DateTimeOffset now,
        string? newPasswordHash = null,
        bool removePassword = false)
    {
        var terminalError = GetTerminalError(now);
        if (terminalError is not null)
        {
            return Result.Fail(terminalError);
        }

        if (removePassword && newPasswordHash is not null)
        {
            return Result.Fail(ShareLinkError.InvalidState("Password replacement and removal are mutually exclusive."));
        }

        policy = policy with { Title = policy.Title?.Trim() };
        var validation = ValidatePolicy(policy, newPasswordHash, now);
        if (validation.IsFailed)
        {
            return validation;
        }

        if (policy.MaxDownloadCount < DownloadCompletedCount)
        {
            return Result.Fail(ShareLinkError.DownloadLimitTooSmall());
        }

        if (policy == Policy && newPasswordHash is null && (!removePassword || PasswordHash is null))
        {
            return Result.Ok();
        }

        return ApplyChange(now, () =>
        {
            Policy = policy;
            PasswordHash = removePassword ? null : newPasswordHash ?? PasswordHash;
        }, () => new ShareLinkUpdated(PublicId, Version, Location.SpacePublicId, Location.MountPublicId, now));
    }

    public Result Disable(DateTimeOffset now) => SetActivation(ShareLinkStatus.Disabled, now);

    public Result Activate(DateTimeOffset now) => SetActivation(ShareLinkStatus.Active, now);

    public Result Revoke(DateTimeOffset now, ShareLinkRevocationReason reason = ShareLinkRevocationReason.Direct)
    {
        if (!Enum.IsDefined(reason)) throw new ArgumentOutOfRangeException(nameof(reason));
        if (GetTerminalError(now) is not null)
        {
            return Result.Ok();
        }

        return ApplyChange(now, () =>
        {
            Status = ShareLinkStatus.Revoked;
            RevokedAt = now;
        }, () => new ShareLinkRevoked(PublicId, Version, Location.SpacePublicId, Location.MountPublicId, reason, now));
    }

    public Result Expire(DateTimeOffset now)
    {
        if (Status is ShareLinkStatus.Revoked or ShareLinkStatus.Expired)
        {
            return Result.Ok();
        }

        if (GetEffectiveStatus(now) != ShareLinkStatus.Expired)
        {
            return Result.Fail(ShareLinkError.InvalidState("Share link has not reached its expiry time."));
        }

        return ApplyChange(now, () => Status = ShareLinkStatus.Expired,
            () => new ShareLinkExpired(PublicId, Version, Location.SpacePublicId, Location.MountPublicId, now));
    }

    private Result SetActivation(ShareLinkStatus status, DateTimeOffset now)
    {
        var terminalError = GetTerminalError(now);
        if (terminalError is not null)
        {
            return Result.Fail(terminalError);
        }

        if (Status == status)
        {
            return Result.Ok();
        }

        return ApplyChange(now, () =>
        {
            Status = status;
            DisabledAt = status == ShareLinkStatus.Disabled ? now : null;
        }, () => status == ShareLinkStatus.Active
            ? new ShareLinkActivated(PublicId, Version, Location.SpacePublicId, Location.MountPublicId, now)
            : new ShareLinkDisabled(PublicId, Version, Location.SpacePublicId, Location.MountPublicId, now));
    }

    private ShareLinkError? GetTerminalError(DateTimeOffset now) => GetEffectiveStatus(now) switch
    {
        ShareLinkStatus.Revoked => ShareLinkError.Revoked(),
        ShareLinkStatus.Expired => ShareLinkError.Expired(),
        _ => null,
    };

    private Result ApplyChange(DateTimeOffset now, Action change, Func<IDomainEvent> createEvent)
    {
        if (now.Offset != TimeSpan.Zero || now < UpdatedAt || Version == long.MaxValue)
        {
            return Result.Fail(ShareLinkError.InvalidState("Share link cannot advance its version or update time."));
        }

        change();
        UpdatedAt = now;
        Version++;
        Raise(createEvent());
        return Result.Ok();
    }

    private static Result ValidatePolicy(ShareLinkPolicy policy, string? passwordHash, DateTimeOffset minimumExpiry)
    {
        if (policy.Title is { Length: 0 or > 255 } || policy.Title != policy.Title?.Trim())
        {
            return Result.Fail(ShareLinkError.InvalidState("Share link title must contain 1 to 255 characters after trimming."));
        }

        if (policy.ExpiresAt is DateTimeOffset expiry && (expiry.Offset != TimeSpan.Zero || expiry <= minimumExpiry))
        {
            return Result.Fail(ShareLinkError.InvalidState("Share link expiry must be UTC and in the future."));
        }

        if (policy.MaxDownloadCount is < 1)
        {
            return Result.Fail(ShareLinkError.InvalidState("Share link download limit must be positive."));
        }

        if (passwordHash is not null && string.IsNullOrWhiteSpace(passwordHash))
        {
            return Result.Fail(ShareLinkError.InvalidState("Share link password hash must not be empty."));
        }

        return Result.Ok();
    }

    private static void ValidateSnapshotTimestamp(
        DateTimeOffset? value,
        string parameterName,
        DateTimeOffset createdAt,
        DateTimeOffset? upperBound)
    {
        if (value is DateTimeOffset timestamp &&
            (timestamp.Offset != TimeSpan.Zero || timestamp < createdAt || timestamp > upperBound))
        {
            throw new ArgumentException("Invalid persisted share link timestamp.", parameterName);
        }
    }
}
