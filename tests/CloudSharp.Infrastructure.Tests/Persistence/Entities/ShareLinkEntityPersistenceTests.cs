using CloudSharp.Core.Common.Tokens;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using CloudSharp.Infrastructure.Tests.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NUnit.Framework;
using static CloudSharp.Infrastructure.Tests.Persistence.Repositories.FolderRepositoryTestDatabase;

namespace CloudSharp.Infrastructure.Tests.Persistence.Entities;

[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class ShareLinkEntityPersistenceTests
{
    private readonly FolderRepositoryTestDatabase database = new("cloudsharp_share_link_mapping_tests");

    [OneTimeSetUp]
    public Task OneTimeSetUp() => database.StartAsync();

    [SetUp]
    public Task SetUp() => database.ResetAsync();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await database.DisposeAsync();

    [TestCase(ShareLinkStatus.Active, false)]
    [TestCase(ShareLinkStatus.Disabled, true)]
    [TestCase(ShareLinkStatus.Revoked, true)]
    [TestCase(ShareLinkStatus.Expired, true)]
    public async Task SaveChangesAsync_ShouldRestoreStoredLink(ShareLinkStatus status, bool disabled)
    {
        var file = await database.InsertFileAsync(database.MountId, null, "shared.pdf");
        var publicId = Guid.CreateVersion7();
        // 허용 값 false가 DB 기본값 true로 바뀌지 않는지도 함께 본다.
        var policy = new ShareLinkPolicy("Shared", UpdatedAt, AllowPreview: false, AllowDownload: false, MaxDownloadCount: 5);
        ShareLink Link(long id) => ShareLink.Reconstitute(id, publicId, SpaceId, database.MountId, UserId,
            Token("stored"), ShareLinkTarget.File(SpaceId, database.MountId, file.Id), status, policy, "password-hash",
            5, 3, UpdatedAt, 9, CreatedAt, UpdatedAt, disabled ? TrashedAt : null,
            status == ShareLinkStatus.Revoked ? PurgedAt : null);
        await using var scope = database.CreateScope();
        var context = scope.Context;
        var entity = ShareLinkEntity.FromDomain(Link(0));

        context.ShareLinks.Add(entity);
        await context.SaveChangesAsync();

        var stored = (await context.ShareLinks.AsNoTracking().SingleAsync()).ToDomain(default);
        Assert.That(entity.Id, Is.Positive);
        Assert.That(stored, Is.EqualTo(Link(entity.Id)).UsingPropertiesComparer());
    }

    [TestCaseSource(nameof(InvalidRows))]
    public async Task SaveChangesAsync_ShouldRejectInvalidRow(Action<ShareLinkEntity> corrupt, string constraint)
    {
        var file = await database.InsertFileAsync(database.MountId, null, "shared.pdf");
        await using var scope = database.CreateScope();
        var entity = NewFileLink(file.Id);
        corrupt(entity);

        scope.Context.ShareLinks.Add(entity);

        AssertPostgresViolation(scope.Context, PostgresErrorCodes.CheckViolation, constraint);
    }

    [Test]
    public async Task SaveChangesAsync_ShouldRejectDuplicateTokenHash()
    {
        var file = await database.InsertFileAsync(database.MountId, null, "shared.pdf");
        await using var scope = database.CreateScope();

        scope.Context.ShareLinks.AddRange(NewFileLink(file.Id), NewFileLink(file.Id));

        AssertPostgresViolation(scope.Context, PostgresErrorCodes.UniqueViolation, "ux_share_links_token_hash");
    }

    [TestCase(true, false, "fk_share_links_file")]
    [TestCase(false, false, "fk_share_links_folder")]
    [TestCase(true, true, "fk_share_links_mount")]
    public async Task SaveChangesAsync_ShouldRejectMismatchedSpaceOrMount(bool fileTarget, bool otherSpace, string constraint)
    {
        var file = await database.InsertFileAsync(database.MountId, null, "shared.pdf");
        var folder = await database.InsertFolderAsync(database.MountId, null, "shared");
        await using var scope = database.CreateScope();
        var spaceId = otherSpace ? OtherSpaceId : SpaceId;
        var mountId = otherSpace ? database.MountId : database.OtherMountId;
        var target = fileTarget
            ? ShareLinkTarget.File(spaceId, mountId, file.Id)
            : ShareLinkTarget.Folder(spaceId, mountId, folder.Id);

        scope.Context.ShareLinks.Add(NewLink(target));

        AssertPostgresViolation(scope.Context, PostgresErrorCodes.ForeignKeyViolation, constraint);
    }

    private static IEnumerable<TestCaseData> InvalidRows()
    {
        yield return Case("two targets", link => link.FolderId = link.FileId, "chk_share_links_target");
        yield return Case("target type differs", link => link.TargetType = ContentTargetType.Folder, "chk_share_links_target");
        yield return Case("completed over attempts", link => link.DownloadCompletedCount = 1, "chk_share_links_counts");
        yield return Case("completed over limit", link =>
            (link.DownloadAttemptCount, link.DownloadCompletedCount, link.MaxDownloadCount) = (2, 2, 1), "chk_share_links_limit");
        yield return Case("zero limit", link => link.MaxDownloadCount = 0, "chk_share_links_limit");
        yield return Case("zero version", link => link.Version = 0, "chk_share_links_version");
        yield return Case("expiry at creation", link => link.ExpiresAt = link.CreatedAt, "chk_share_links_expiry");
        yield return Case("disabled without time", link => link.Status = ShareLinkStatus.Disabled, "chk_share_links_disabled");
        yield return Case("revoked without time", link => link.Status = ShareLinkStatus.Revoked, "chk_share_links_revoked");
        yield return Case("expired without expiry", link => link.Status = ShareLinkStatus.Expired, "chk_share_links_expired");

        static TestCaseData Case(string name, Action<ShareLinkEntity> corrupt, string constraint) =>
            new TestCaseData(corrupt, constraint).SetArgDisplayNames(name, constraint);
    }

    private ShareLinkEntity NewFileLink(long fileId) => NewLink(ShareLinkTarget.File(SpaceId, database.MountId, fileId));

    private static ShareLinkEntity NewLink(ShareLinkTarget target) => ShareLinkEntity.FromDomain(
        ShareLink.Create(target.SpaceId, target.MountId, UserId, Token("same"), target, new(), null, CreatedAt).Value);

    private static TokenHash Token(string value) => TokenHash.Reconstitute($"{value}-token-hash");

    private static void AssertPostgresViolation(AppDbContext context, string sqlState, string constraint)
    {
        var failure = Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        Assert.That(failure!.InnerException, Is.TypeOf<PostgresException>());
        var error = (PostgresException)failure.InnerException!;
        Assert.Multiple(() =>
        {
            Assert.That(error.SqlState, Is.EqualTo(sqlState));
            Assert.That(error.ConstraintName, Is.EqualTo(constraint));
        });
    }
}
