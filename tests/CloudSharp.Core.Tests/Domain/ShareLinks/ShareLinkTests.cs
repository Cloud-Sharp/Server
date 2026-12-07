using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Tokens;
using CloudSharp.Core.Domain.ShareLinks;
using NUnit.Framework;

namespace CloudSharp.Core.Tests.Domain.ShareLinks;

public sealed class ShareLinkTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TokenHash TokenHash = TokenHash.Reconstitute("share-token-hash");
    private static readonly ShareLinkTarget Target = ShareLinkTarget.Folder(1, 2, 3);

    [Test]
    public void Create_RejectsTargetOutsideMount()
    {
        var result = ShareLink.Create(1, 4, 5, TokenHash, Target, new(), null, Now);

        Assert.That(result.Errors.Single(), Is.TypeOf<ShareLinkError>());
        Assert.That(result.Errors.Single().Metadata["ErrorCode"], Is.EqualTo(ErrorCodes.ShareLink.InvalidTarget));
    }

    [Test]
    public void Expiry_BlocksAccessBeforeWorkerPersistsStatus()
    {
        var expiresAt = Now.AddHours(1);
        var link = Create(new(ExpiresAt: expiresAt));

        Assert.That(link.Disable(Now).IsSuccess, Is.True);
        Assert.That(link.GetEffectiveStatus(expiresAt), Is.EqualTo(ShareLinkStatus.Expired));
        Assert.That(link.Status, Is.EqualTo(ShareLinkStatus.Disabled));
        Assert.That(link.CanBrowse(expiresAt), Is.False);
        Assert.That(link.Activate(expiresAt).IsFailed, Is.True);
        Assert.That(link.UpdatePolicy(new(), expiresAt).IsFailed, Is.True);
        Assert.That(link.Revoke(expiresAt).IsSuccess, Is.True);
        Assert.That(link.Version, Is.EqualTo(2));

        Assert.That(link.Expire(expiresAt).IsSuccess, Is.True);
        Assert.That(link.Status, Is.EqualTo(ShareLinkStatus.Expired));
        Assert.That(link.Version, Is.EqualTo(3));
    }

    [Test]
    public void ActivationAndRevocation_AreIdempotent()
    {
        var link = Create(new());
        var disabledAt = Now.AddMinutes(1);

        Assert.That(link.Activate(Now).IsSuccess, Is.True);
        Assert.That(link.Version, Is.EqualTo(1));
        Assert.That(link.Disable(disabledAt).IsSuccess, Is.True);
        Assert.That(link.Disable(disabledAt.AddMinutes(1)).IsSuccess, Is.True);
        Assert.That(link.DisabledAt, Is.EqualTo(disabledAt));
        Assert.That(link.Version, Is.EqualTo(2));
        Assert.That(link.Activate(disabledAt.AddMinutes(2)).IsSuccess, Is.True);
        Assert.That(link.DisabledAt, Is.Null);
        Assert.That(link.Revoke(disabledAt.AddMinutes(3)).IsSuccess, Is.True);
        Assert.That(link.Revoke(disabledAt.AddMinutes(4)).IsSuccess, Is.True);
        Assert.That(link.Disable(disabledAt.AddMinutes(4)).IsFailed, Is.True);
        Assert.That(link.Version, Is.EqualTo(4));
    }

    [Test]
    public void UpdatePolicy_DownloadLimitOnlyBlocksDownloadAndPreservesCounters()
    {
        var lastAccessedAt = Now.AddMinutes(2);
        var link = ShareLink.Reconstitute(1, Guid.CreateVersion7(), 1, 2, 5, TokenHash, Target,
            ShareLinkStatus.Active, new(MaxDownloadCount: 2), null, 3, 2, lastAccessedAt,
            1, Now, Now, null, null);

        Assert.That(link.CanDownload(Now), Is.False);
        Assert.That(link.CanPreview(Now), Is.True);
        Assert.That(link.CanBrowse(Now), Is.True);
        Assert.That(link.UpdatePolicy(new(MaxDownloadCount: 1), lastAccessedAt).IsFailed, Is.True);
        Assert.That(link.Version, Is.EqualTo(1));

        Assert.That(link.UpdatePolicy(new(), lastAccessedAt).IsSuccess, Is.True);
        Assert.That(link.CanDownload(lastAccessedAt), Is.True);
        Assert.That(link.DownloadAttemptCount, Is.EqualTo(3));
        Assert.That(link.DownloadCompletedCount, Is.EqualTo(2));
        Assert.That(link.LastAccessedAt, Is.EqualTo(lastAccessedAt));
    }

    [Test]
    public void UpdatePolicy_ReplacingPasswordAdvancesVersionEvenWhenHashMatches()
    {
        var link = Create(new(Title: "  Shared folder  "));
        const string passwordHash = "encoded-password-hash";

        Assert.That(link.Title, Is.EqualTo("Shared folder"));
        Assert.That(link.UpdatePolicy(link.Policy, Now, removePassword: true).IsSuccess, Is.True);
        Assert.That(link.Version, Is.EqualTo(1));
        Assert.That(link.UpdatePolicy(link.Policy, Now, newPasswordHash: passwordHash).IsSuccess, Is.True);
        Assert.That(link.UpdatePolicy(link.Policy, Now, newPasswordHash: passwordHash).IsSuccess, Is.True);
        Assert.That(link.PasswordHash, Is.EqualTo(passwordHash));
        Assert.That(link.Version, Is.EqualTo(3));
        Assert.That(link.UpdatePolicy(link.Policy, Now, removePassword: true).IsSuccess, Is.True);
        Assert.That(link.PasswordHash, Is.Null);
        Assert.That(link.Version, Is.EqualTo(4));
    }

    private static ShareLink Create(ShareLinkPolicy policy) =>
        ShareLink.Create(1, 2, 5, TokenHash, Target, policy, null, Now).Value;
}
