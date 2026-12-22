using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Tokens;
using CloudSharp.Core.Domain.ShareLinks;
using FluentResults;
using NUnit.Framework;

namespace CloudSharp.Core.Tests.Domain.ShareLinks;

[TestFixture]
public sealed class ShareLinkTests
{
    private const long StoredVersion = 4;
    private const string PasswordHash = "encoded-password-hash";
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ExpiresAt = Now.AddHours(1);
    private static readonly Guid LinkPublicId = Guid.Parse("01977b57-1b2c-7d3e-8f40-5a6b7c8d0501");
    private static readonly TokenHash TokenHash = TokenHash.Reconstitute("share-token-hash");
    private static readonly ShareLinkTarget Target = ShareLinkTarget.Folder(1, 2, 3);

    [TestCase(1, 4)]
    [TestCase(9, 2)]
    public void Create_ShouldReturnInvalidTargetError(long spaceId, long mountId)
    {
        // Act
        var result = ShareLink.Create(spaceId, mountId, 5, TokenHash, Target, new(), null, Now);

        // Assert
        Assert.That(result.Errors.Single(), Is.TypeOf<ShareLinkError>());
        AssertError(result, ErrorCodes.ShareLink.InvalidTarget);
    }

    [Test]
    public void Create_ShouldTrimTitle()
    {
        // Act
        var result = ShareLink.Create(1, 2, 5, TokenHash, Target, new(Title: "  Shared folder  "), null, Now);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.Title, Is.EqualTo("Shared folder"));
        Assert.That(result.Value.Version, Is.EqualTo(1));
    }

    [Test]
    public void Reconstitute_ShouldRejectAccessBeforeCreation()
    {
        // Arrange
        var beforeCreation = Now.AddDays(-1).AddTicks(-1);

        // Act
        TestDelegate act = () => Stored(ShareLinkStatus.Active, lastAccessedAt: beforeCreation);

        // Assert
        Assert.That(act, Throws.ArgumentException);
    }

    [TestCase(ShareLinkStatus.Active)]
    [TestCase(ShareLinkStatus.Disabled)]
    public void GetEffectiveStatus_ShouldReturnExpiredAtExpiryTime(ShareLinkStatus status)
    {
        // Arrange
        var link = Stored(status);

        // Act
        var effectiveStatus = link.GetEffectiveStatus(ExpiresAt);

        // Assert
        Assert.That(effectiveStatus, Is.EqualTo(ShareLinkStatus.Expired));
        Assert.That(link.Status, Is.EqualTo(status));
        Assert.That(link.CanBrowse(ExpiresAt), Is.False);
        Assert.That(link.CanPreview(ExpiresAt), Is.False);
        Assert.That(link.CanDownload(ExpiresAt), Is.False);
    }

    [Test]
    public void CanDownload_ShouldBlockOnlyDownloadAtLimit()
    {
        // Arrange
        var link = Stored(ShareLinkStatus.Active, new(MaxDownloadCount: 2), completedCount: 2);

        // Act
        var canDownload = link.CanDownload(Now);

        // Assert
        Assert.That(canDownload, Is.False);
        Assert.That(link.CanPreview(Now), Is.True);
        Assert.That(link.CanBrowse(Now), Is.True);
    }

    [Test]
    public void Activate_ShouldClearDisableTime()
    {
        // Arrange
        var link = Stored(ShareLinkStatus.Disabled);
        var activatedAt = Now.AddMinutes(1);

        // Act
        var result = link.Activate(activatedAt);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(link.Status, Is.EqualTo(ShareLinkStatus.Active));
        Assert.That(link.DisabledAt, Is.Null);
        Assert.That(link.UpdatedAt, Is.EqualTo(activatedAt));
        Assert.That(link.Version, Is.EqualTo(StoredVersion + 1));
    }

    [Test]
    public void Activate_ShouldKeepActiveLinkUnchanged()
    {
        // Arrange
        var link = Stored(ShareLinkStatus.Active);

        // Act
        var result = link.Activate(Now.AddMinutes(1));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(link.UpdatedAt, Is.EqualTo(Now));
        Assert.That(link.Version, Is.EqualTo(StoredVersion));
    }

    [TestCase(ShareLinkStatus.Disabled, ErrorCodes.ShareLink.Expired)]
    [TestCase(ShareLinkStatus.Expired, ErrorCodes.ShareLink.Expired)]
    [TestCase(ShareLinkStatus.Revoked, ErrorCodes.ShareLink.Revoked)]
    public void Activate_ShouldReturnEndedLinkError(ShareLinkStatus status, string errorCode)
    {
        // Arrange
        var link = Stored(status);

        // Act
        var result = link.Activate(ExpiresAt);

        // Assert
        AssertError(result, errorCode);
        Assert.That(link.Status, Is.EqualTo(status));
        Assert.That(link.Version, Is.EqualTo(StoredVersion));
    }

    [Test]
    public void Disable_ShouldKeepFirstDisableTime()
    {
        // Arrange
        var link = Stored(ShareLinkStatus.Disabled);

        // Act
        var result = link.Disable(Now.AddMinutes(1));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(link.DisabledAt, Is.EqualTo(Now));
        Assert.That(link.Version, Is.EqualTo(StoredVersion));
    }

    [TestCase(ShareLinkStatus.Active, ErrorCodes.ShareLink.Expired)]
    [TestCase(ShareLinkStatus.Expired, ErrorCodes.ShareLink.Expired)]
    [TestCase(ShareLinkStatus.Revoked, ErrorCodes.ShareLink.Revoked)]
    public void Disable_ShouldReturnEndedLinkError(ShareLinkStatus status, string errorCode)
    {
        // Arrange
        var link = Stored(status);

        // Act
        var result = link.Disable(ExpiresAt);

        // Assert
        AssertError(result, errorCode);
        Assert.That(link.Status, Is.EqualTo(status));
        Assert.That(link.Version, Is.EqualTo(StoredVersion));
    }

    [TestCase(ShareLinkStatus.Active)]
    [TestCase(ShareLinkStatus.Disabled)]
    public void Revoke_ShouldRecordRevocation(ShareLinkStatus status)
    {
        // Arrange
        var link = Stored(status);
        var revokedAt = Now.AddMinutes(1);

        // Act
        var result = link.Revoke(revokedAt);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(link.Status, Is.EqualTo(ShareLinkStatus.Revoked));
        Assert.That(link.RevokedAt, Is.EqualTo(revokedAt));
        Assert.That(link.UpdatedAt, Is.EqualTo(revokedAt));
        Assert.That(link.Version, Is.EqualTo(StoredVersion + 1));
    }

    [TestCase(ShareLinkStatus.Disabled)]
    [TestCase(ShareLinkStatus.Expired)]
    [TestCase(ShareLinkStatus.Revoked)]
    public void Revoke_ShouldKeepEndedLinkUnchanged(ShareLinkStatus status)
    {
        // Arrange
        var link = Stored(status);

        // Act
        var result = link.Revoke(ExpiresAt);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(link.Status, Is.EqualTo(status));
        Assert.That(link.Version, Is.EqualTo(StoredVersion));
    }

    [TestCase(ShareLinkStatus.Active)]
    [TestCase(ShareLinkStatus.Disabled)]
    public void Expire_ShouldPersistExpiredStatus(ShareLinkStatus status)
    {
        // Arrange
        var link = Stored(status);

        // Act
        var result = link.Expire(ExpiresAt);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(link.Status, Is.EqualTo(ShareLinkStatus.Expired));
        Assert.That(link.UpdatedAt, Is.EqualTo(ExpiresAt));
        Assert.That(link.Version, Is.EqualTo(StoredVersion + 1));
    }

    [Test]
    public void Expire_ShouldReturnInvalidStateError()
    {
        // Arrange
        var link = Stored(ShareLinkStatus.Active);

        // Act
        var result = link.Expire(ExpiresAt.AddTicks(-1));

        // Assert
        AssertError(result, ErrorCodes.ShareLink.InvalidState);
        Assert.That(link.Status, Is.EqualTo(ShareLinkStatus.Active));
        Assert.That(link.Version, Is.EqualTo(StoredVersion));
    }

    [Test]
    public void UpdatePolicy_ShouldPreserveDownloadCountersAndAccessTime()
    {
        // Arrange
        var lastAccessedAt = Now.AddMinutes(2);
        var link = Stored(ShareLinkStatus.Active, new(MaxDownloadCount: 2), completedCount: 2, lastAccessedAt: lastAccessedAt);
        var changedAt = Now.AddMinutes(3);

        // Act
        var result = link.UpdatePolicy(new(), changedAt);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(link.CanDownload(changedAt), Is.True);
        Assert.That(link.DownloadAttemptCount, Is.EqualTo(3));
        Assert.That(link.DownloadCompletedCount, Is.EqualTo(2));
        Assert.That(link.LastAccessedAt, Is.EqualTo(lastAccessedAt));
        Assert.That(link.Version, Is.EqualTo(StoredVersion + 1));
    }

    [Test]
    public void UpdatePolicy_ShouldReturnDownloadLimitTooSmallError()
    {
        // Arrange
        var link = Stored(ShareLinkStatus.Active, new(MaxDownloadCount: 2), completedCount: 2);

        // Act
        var result = link.UpdatePolicy(new(MaxDownloadCount: 1), Now.AddMinutes(1));

        // Assert
        AssertError(result, ErrorCodes.ShareLink.DownloadLimitTooSmall);
        Assert.That(link.MaxDownloadCount, Is.EqualTo(2));
        Assert.That(link.Version, Is.EqualTo(StoredVersion));
    }

    [Test]
    public void UpdatePolicy_ShouldAdvanceVersionForEachPasswordReplacement()
    {
        // Arrange
        var link = Stored(ShareLinkStatus.Active, passwordHash: PasswordHash);
        var changedAt = Now.AddMinutes(1);

        // Act
        var first = link.UpdatePolicy(link.Policy, changedAt, newPasswordHash: PasswordHash);
        var second = link.UpdatePolicy(link.Policy, changedAt, newPasswordHash: PasswordHash);

        // Assert
        Assert.That(first.IsSuccess, Is.True);
        Assert.That(second.IsSuccess, Is.True);
        Assert.That(link.PasswordHash, Is.EqualTo(PasswordHash));
        Assert.That(link.Version, Is.EqualTo(StoredVersion + 2));
    }

    [TestCase(PasswordHash, 1)]
    [TestCase(null, 0)]
    public void UpdatePolicy_ShouldRemovePassword(string? storedPasswordHash, long versionIncrement)
    {
        // Arrange
        var link = Stored(ShareLinkStatus.Active, passwordHash: storedPasswordHash);

        // Act
        var result = link.UpdatePolicy(link.Policy, Now.AddMinutes(1), removePassword: true);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(link.PasswordHash, Is.Null);
        Assert.That(link.Version, Is.EqualTo(StoredVersion + versionIncrement));
    }

    [TestCase(ShareLinkStatus.Active, ErrorCodes.ShareLink.Expired)]
    [TestCase(ShareLinkStatus.Expired, ErrorCodes.ShareLink.Expired)]
    [TestCase(ShareLinkStatus.Revoked, ErrorCodes.ShareLink.Revoked)]
    public void UpdatePolicy_ShouldReturnEndedLinkError(ShareLinkStatus status, string errorCode)
    {
        // Arrange
        var link = Stored(status);

        // Act
        var result = link.UpdatePolicy(new(Title: "Changed"), ExpiresAt);

        // Assert
        AssertError(result, errorCode);
        Assert.That(link.Title, Is.Null);
        Assert.That(link.Version, Is.EqualTo(StoredVersion));
    }

    /// <summary>
    /// <see cref="Now"/>에 마지막으로 바뀐 링크다. 기본 정책은 <see cref="ExpiresAt"/>에 만료되며,
    /// 저장 상태가 EXPIRED이면 만료 시각에 마지막으로 바뀐 것으로 복원한다.
    /// </summary>
    private static ShareLink Stored(
        ShareLinkStatus status,
        ShareLinkPolicy? policy = null,
        long completedCount = 0,
        DateTimeOffset? lastAccessedAt = null,
        string? passwordHash = null) =>
        ShareLink.Reconstitute(
            1, LinkPublicId, 1, 2, 5, TokenHash, Target, status, policy ?? new(ExpiresAt: ExpiresAt), passwordHash,
            completedCount + 1, completedCount, lastAccessedAt, StoredVersion, Now.AddDays(-1),
            status == ShareLinkStatus.Expired ? ExpiresAt : Now,
            status == ShareLinkStatus.Disabled ? Now : null,
            status == ShareLinkStatus.Revoked ? Now : null);

    private static void AssertError(ResultBase result, string errorCode)
    {
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors.Single().Metadata[CloudSharpError.ErrorCodeMetadataKey], Is.EqualTo(errorCode));
    }
}
