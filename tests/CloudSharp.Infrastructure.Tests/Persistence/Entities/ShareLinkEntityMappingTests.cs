using CloudSharp.Core.Common.Tokens;
using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Infrastructure.Persistence.Entities;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Entities;

[TestFixture]
public sealed class ShareLinkEntityMappingTests
{
    private static readonly DateTimeOffset CreatedAt = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset UpdatedAt = CreatedAt.AddHours(2);
    private static readonly ContentLocation Location = new(Guid.CreateVersion7(), Guid.CreateVersion7());
    private static readonly ShareLinkPolicy FullPolicy = new("Shared", UpdatedAt.AddDays(1), false, false, 5);

    [Test]
    public void FromDomain_ShouldRoundTripNewLink()
    {
        var link = ShareLink.Create(3, 5, 7, Token("new"), ShareLinkTarget.Folder(3, 5, 11), new(), null,
            CreatedAt, Location).Value;

        var entity = ShareLinkEntity.FromDomain(link);
        var restored = entity.ToDomain(Location);

        Assert.Multiple(() =>
        {
            Assert.That(entity.Id, Is.Zero);
            Assert.That(restored.DomainEvents, Is.Empty);
            Assert.That(link.DomainEvents, Has.Count.EqualTo(1));
            link.RemoveDomainEvents(link.DomainEvents);
            Assert.That(restored, Is.EqualTo(link).UsingPropertiesComparer());
        });
    }

    [TestCaseSource(nameof(StoredLinks))]
    public void FromDomain_ShouldRoundTripStoredLink(ShareLink link)
    {
        var entity = ShareLinkEntity.FromDomain(link);
        var restored = entity.ToDomain(Location);

        Assert.Multiple(() =>
        {
            Assert.That(entity.Id, Is.EqualTo(link.Id));
            Assert.That(restored, Is.Not.SameAs(link));
            Assert.That(restored, Is.EqualTo(link).UsingPropertiesComparer());
        });
    }

    [Test]
    public void UpdateFrom_ShouldClearOptionalValuesAndRetainFixedAndCountedValues()
    {
        var entity = ShareLinkEntity.FromDomain(Stored(
            ShareLinkStatus.Disabled, FullPolicy, "password-hash", 5, 3, UpdatedAt, disabledAt: UpdatedAt));
        var before = (entity.PublicId, entity.TokenHash, entity.CreatedByUserId, entity.FileId, entity.CreatedAt);
        var changed = ShareLink.Reconstitute(0, Guid.CreateVersion7(), 3, 5, 9, Token("other"),
            ShareLinkTarget.File(3, 5, 13), ShareLinkStatus.Active, new(), null, 0, 0, null, 10,
            CreatedAt.AddMinutes(1), UpdatedAt.AddMinutes(1), null, null);

        entity.UpdateFrom(changed);

        Assert.Multiple(() =>
        {
            Assert.That(entity.Id, Is.EqualTo(31));
            Assert.That((entity.PublicId, entity.TokenHash, entity.CreatedByUserId, entity.FileId, entity.CreatedAt),
                Is.EqualTo(before));
            Assert.That((entity.DownloadAttemptCount, entity.DownloadCompletedCount, entity.LastAccessedAt),
                Is.EqualTo((5L, 3L, (DateTimeOffset?)UpdatedAt)));
            Assert.That(entity.Title, Is.Null);
            Assert.That(entity.PasswordHash, Is.Null);
            Assert.That(entity.ExpiresAt, Is.Null);
            Assert.That(entity.MaxDownloadCount, Is.Null);
            Assert.That(entity.DisabledAt, Is.Null);
            Assert.That(entity.AllowPreview, Is.True);
            Assert.That(entity.AllowDownload, Is.True);
            Assert.That(entity.Status, Is.EqualTo(ShareLinkStatus.Active));
            Assert.That(entity.Version, Is.EqualTo(changed.Version));
            Assert.That(entity.UpdatedAt, Is.EqualTo(changed.UpdatedAt));
        });
    }

    [TestCase(ContentTargetType.File, 11L, 13L)]
    [TestCase(ContentTargetType.File, null, 13L)]
    [TestCase(ContentTargetType.Folder, 11L, null)]
    [TestCase(ContentTargetType.Folder, null, null)]
    public void ToDomain_ShouldRejectMismatchedTarget(ContentTargetType type, long? fileId, long? folderId)
    {
        var entity = ShareLinkEntity.FromDomain(Stored(ShareLinkStatus.Active, new()));
        (entity.TargetType, entity.FileId, entity.FolderId) = (type, fileId, folderId);

        Assert.Throws<InvalidOperationException>(() => entity.ToDomain(Location));
    }

    private static IEnumerable<TestCaseData> StoredLinks()
    {
        yield return Case("active with every option",
            Stored(ShareLinkStatus.Active, FullPolicy, "password-hash", 5, 3, UpdatedAt));
        yield return Case("disabled", Stored(ShareLinkStatus.Disabled, new(), disabledAt: UpdatedAt));
        yield return Case("revoked while disabled",
            Stored(ShareLinkStatus.Revoked, new(), disabledAt: CreatedAt.AddHours(1), revokedAt: UpdatedAt));
        yield return Case("expired while disabled", Stored(
            ShareLinkStatus.Expired, new(ExpiresAt: UpdatedAt), disabledAt: CreatedAt.AddHours(1)));

        static TestCaseData Case(string name, ShareLink link) => new TestCaseData(link).SetArgDisplayNames(name);
    }

    private static ShareLink Stored(
        ShareLinkStatus status,
        ShareLinkPolicy policy,
        string? passwordHash = null,
        long attempts = 0,
        long completed = 0,
        DateTimeOffset? lastAccessedAt = null,
        DateTimeOffset? disabledAt = null,
        DateTimeOffset? revokedAt = null) =>
        ShareLink.Reconstitute(31, Guid.CreateVersion7(), 3, 5, 7, Token("stored"), ShareLinkTarget.File(3, 5, 11),
            status, policy, passwordHash, attempts, completed, lastAccessedAt, 9, CreatedAt, UpdatedAt,
            disabledAt, revokedAt, Location);

    private static TokenHash Token(string value) => TokenHash.Reconstitute($"{value}-token-hash");
}
