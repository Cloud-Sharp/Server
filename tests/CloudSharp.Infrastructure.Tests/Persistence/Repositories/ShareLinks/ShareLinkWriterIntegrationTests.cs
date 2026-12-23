using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Common.Tokens;
using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.ShareLinks;
using Dapper;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.ShareLinks;

/// <summary>RP-84·85 IShareLinkWriter의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Category("Integration")]
[Category("ShareLinkRepositoryContract")]
[NonParallelizable]
public sealed class ShareLinkWriterIntegrationTests
{
    public enum UpdateVariant
    {
        PolicyChange,
        Activate,
        Revoke,
        Expire,
    }

    private readonly FolderRepositoryTestDatabase database = new("cloudsharp_share_link_writer");
    private ShareLinkRepositoryTestData data = null!;

    [OneTimeSetUp]
    public async Task StartAsync()
    {
        await database.StartAsync();
        data = new ShareLinkRepositoryTestData(database);
    }

    [SetUp]
    public Task ResetAsync() => data.ResetAsync();

    [OneTimeTearDown]
    public async Task StopAsync() => await database.DisposeAsync();

    [Test]
    [Property("CaseId", "RP-84-DB-01")]
    public async Task AddAsync_ShouldPersistEveryColumnWithoutDatabaseDefaults()
    {
        var targetFile = await database.InsertFileAsync(database.MountId, null, "add-file.txt");
        var targetFolder = await database.InsertFolderAsync(database.MountId, null, "add-folder");
        var t = ShareLinkRepositoryTestData.T;
        await using var sql = await database.OpenConnectionAsync();
        var (spacePublicId, mountPublicId) = await data.ReadLocationAsync(sql, database.MountId);
        var location = new ContentLocation(spacePublicId, mountPublicId);
        var fileToken = "token-hash-rp84-file";
        var folderToken = "token-hash-rp84-folder";
        var expiresAt = t.AddDays(3);
        var fileLink = ShareLinkRepositoryAssertions.RequireSuccess(ShareLink.Create(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            FolderRepositoryTestDatabase.UserId,
            TokenHash.Reconstitute(fileToken),
            ShareLinkTarget.File(FolderRepositoryTestDatabase.SpaceId, database.MountId, targetFile.Id),
            new ShareLinkPolicy("File link title", expiresAt, AllowPreview: false, AllowDownload: false,
                MaxDownloadCount: 5),
            "password-hash-rp84",
            t,
            location));
        var folderLink = ShareLinkRepositoryAssertions.RequireSuccess(ShareLink.Create(
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            FolderRepositoryTestDatabase.UserId,
            TokenHash.Reconstitute(folderToken),
            ShareLinkTarget.Folder(FolderRepositoryTestDatabase.SpaceId, database.MountId, targetFolder.Id),
            new ShareLinkPolicy(),
            passwordHash: null,
            t,
            location));

        await using var scope = database.CreateScope();
        var added = await scope.Executor.ExecuteAsync(async ct =>
        {
            var fileId = ShareLinkRepositoryAssertions.RequireSuccess(await scope.ShareLinks.AddAsync(fileLink, ct));
            var folderId = ShareLinkRepositoryAssertions.RequireSuccess(
                await scope.ShareLinks.AddAsync(folderLink, ct));
            var saved = await scope.UnitOfWork.SaveChangesAsync(ct);
            if (saved.IsFailed) return Result.Fail<(long FileId, long FolderId)>(saved.Errors);
            return Result.Ok((fileId, folderId));
        });
        var ids = ShareLinkRepositoryAssertions.RequireSuccess(added);

        var fileRow = await data.ReadShareLinkAsync(sql, ids.Item1);
        var folderRow = await data.ReadShareLinkAsync(sql, ids.Item2);
        Assert.Multiple(() =>
        {
            Assert.That(fileRow.PublicId, Is.EqualTo(fileLink.PublicId));
            Assert.That(fileRow.SpaceId, Is.EqualTo(FolderRepositoryTestDatabase.SpaceId));
            Assert.That(fileRow.MountId, Is.EqualTo(database.MountId));
            Assert.That(fileRow.TargetType, Is.EqualTo("FILE"));
            Assert.That(fileRow.FileId, Is.EqualTo(targetFile.Id));
            Assert.That(fileRow.FolderId, Is.Null);
            Assert.That(fileRow.AllowPreview, Is.False);
            Assert.That(fileRow.AllowDownload, Is.False);
            Assert.That(fileRow.TokenHash, Is.EqualTo(fileToken));
            Assert.That(fileRow.PasswordHash, Is.EqualTo("password-hash-rp84"));
            Assert.That(fileRow.Title, Is.EqualTo("File link title"));
            Assert.That(fileRow.ExpiresAt, Is.EqualTo(expiresAt));
            Assert.That(fileRow.MaxDownloadCount, Is.EqualTo(5));
            Assert.That(fileRow.CreatedByUserId, Is.EqualTo(FolderRepositoryTestDatabase.UserId));
            Assert.That(fileRow.Status, Is.EqualTo("ACTIVE"));
            Assert.That(fileRow.Version, Is.EqualTo(1));
            Assert.That(fileRow.DownloadAttemptCount, Is.Zero);
            Assert.That(fileRow.DownloadCompletedCount, Is.Zero);
            Assert.That(fileRow.CreatedAt, Is.EqualTo(t));
            Assert.That(fileRow.UpdatedAt, Is.EqualTo(t));
            Assert.That(fileRow.LastAccessedAt, Is.Null);
            Assert.That(fileRow.DisabledAt, Is.Null);
            Assert.That(fileRow.RevokedAt, Is.Null);

            Assert.That(folderRow.PublicId, Is.EqualTo(folderLink.PublicId));
            Assert.That(folderRow.SpaceId, Is.EqualTo(FolderRepositoryTestDatabase.SpaceId));
            Assert.That(folderRow.MountId, Is.EqualTo(database.MountId));
            Assert.That(folderRow.TargetType, Is.EqualTo("FOLDER"));
            Assert.That(folderRow.FileId, Is.Null);
            Assert.That(folderRow.FolderId, Is.EqualTo(targetFolder.Id));
            Assert.That(folderRow.AllowPreview, Is.True);
            Assert.That(folderRow.AllowDownload, Is.True);
            Assert.That(folderRow.TokenHash, Is.EqualTo(folderToken));
            Assert.That(folderRow.PasswordHash, Is.Null);
            Assert.That(folderRow.Title, Is.Null);
            Assert.That(folderRow.ExpiresAt, Is.Null);
            Assert.That(folderRow.MaxDownloadCount, Is.Null);
            Assert.That(folderRow.CreatedByUserId, Is.EqualTo(FolderRepositoryTestDatabase.UserId));
            Assert.That(folderRow.Status, Is.EqualTo("ACTIVE"));
            Assert.That(folderRow.Version, Is.EqualTo(1));
            Assert.That(folderRow.DownloadAttemptCount, Is.Zero);
            Assert.That(folderRow.DownloadCompletedCount, Is.Zero);
            Assert.That(folderRow.CreatedAt, Is.EqualTo(t));
            Assert.That(folderRow.UpdatedAt, Is.EqualTo(t));
            Assert.That(folderRow.LastAccessedAt, Is.Null);
            Assert.That(folderRow.DisabledAt, Is.Null);
            Assert.That(folderRow.RevokedAt, Is.Null);
        });
    }

    [TestCase(UpdateVariant.PolicyChange)]
    [TestCase(UpdateVariant.Activate)]
    [TestCase(UpdateVariant.Revoke)]
    [TestCase(UpdateVariant.Expire)]
    [Property("CaseId", "RP-85-DB-01")]
    public async Task UpdateAsync_ShouldPersistEachMutationAndCaptureOneVersionFourEvent(UpdateVariant variant)
    {
        var target = await database.InsertFileAsync(database.MountId, null, $"update-{variant}.txt");
        var t = ShareLinkRepositoryTestData.T;
        var createdAt = t.AddHours(-2);
        var updatedAt = t.AddHours(-1);
        var expiresAt = variant == UpdateVariant.Expire ? t : t.AddDays(2);
        var seeded = await data.InsertShareLinkAsync(
            target,
            ShareLinkStatus.Disabled,
            title: "Policy title",
            passwordHash: "password-hash-rp85",
            expiresAt: expiresAt,
            allowPreview: true,
            allowDownload: false,
            maxDownloadCount: 9,
            version: 3,
            createdAt: createdAt,
            updatedAt: updatedAt,
            disabledAt: updatedAt);

        await using var sql = await database.OpenConnectionAsync();
        var before = await data.ReadShareLinkAsync(sql, seeded.Id);
        var (spacePublicId, mountPublicId) = await data.ReadLocationAsync(sql, database.MountId);
        await using var scope = database.CreateScope();
        var updated = await scope.Executor.ExecuteAsync(async ct =>
        {
            var read = await scope.ShareLinkReader.ReadAsync(database.MountId, seeded.PublicId, ct);
            if (read.IsFailed) return Result.Fail<int>(read.Errors);
            if (read.Value is null) return Result.Fail<int>("The share link was not found.");
            var link = read.Value.Link;
            Assert.Multiple(() =>
            {
                Assert.That(link.Version, Is.EqualTo(3));
                Assert.That(link.Status, Is.EqualTo(ShareLinkStatus.Disabled));
            });
            var expectedVersion = link.Version;
            var mutation = variant switch
            {
                UpdateVariant.PolicyChange => link.UpdatePolicy(
                    new ShareLinkPolicy(
                        Title: null,
                        ExpiresAt: null,
                        AllowPreview: false,
                        AllowDownload: true,
                        MaxDownloadCount: null),
                    t,
                    removePassword: true),
                UpdateVariant.Activate => link.Activate(t),
                UpdateVariant.Revoke => link.Revoke(t),
                UpdateVariant.Expire => link.Expire(t),
                _ => throw new ArgumentOutOfRangeException(nameof(variant)),
            };
            if (mutation.IsFailed) return Result.Fail<int>(mutation.Errors);
            var registered = await scope.ShareLinks.UpdateAsync(link, expectedVersion, ct);
            if (registered.IsFailed) return Result.Fail<int>(registered.Errors);
            return await scope.UnitOfWork.SaveChangesAsync(ct);
        });
        ShareLinkRepositoryAssertions.AssertSuccess(updated);

        var after = await data.ReadShareLinkAsync(sql, seeded.Id);
        var outbox = await data.ReadOutboxAsync(sql);
        Assert.Multiple(() =>
        {
            Assert.That(after.Version, Is.EqualTo(4));
            Assert.That(after.UpdatedAt, Is.EqualTo(t));
            Assert.That(after.PublicId, Is.EqualTo(before.PublicId));
            Assert.That(after.TokenHash, Is.EqualTo(before.TokenHash));
            Assert.That(after.TargetType, Is.EqualTo(before.TargetType));
            Assert.That(after.FileId, Is.EqualTo(before.FileId));
            Assert.That(after.FolderId, Is.EqualTo(before.FolderId));
            Assert.That(after.CreatedByUserId, Is.EqualTo(before.CreatedByUserId));
            Assert.That(after.CreatedAt, Is.EqualTo(before.CreatedAt));
            Assert.That(outbox, Has.Count.EqualTo(1));
        });

        switch (variant)
        {
            case UpdateVariant.PolicyChange:
                Assert.Multiple(() =>
                {
                    Assert.That(after.Title, Is.Null);
                    Assert.That(after.ExpiresAt, Is.Null);
                    Assert.That(after.MaxDownloadCount, Is.Null);
                    Assert.That(after.PasswordHash, Is.Null);
                    Assert.That(after.AllowPreview, Is.False);
                    Assert.That(after.AllowDownload, Is.True);
                    Assert.That(after.Status, Is.EqualTo("DISABLED"));
                    Assert.That(after.DisabledAt, Is.EqualTo(before.DisabledAt));
                });
                break;
            case UpdateVariant.Activate:
                Assert.Multiple(() =>
                {
                    Assert.That(after.Status, Is.EqualTo("ACTIVE"));
                    Assert.That(after.DisabledAt, Is.Null);
                    Assert.That(after.RevokedAt, Is.Null);
                });
                break;
            case UpdateVariant.Revoke:
                Assert.Multiple(() =>
                {
                    Assert.That(after.Status, Is.EqualTo("REVOKED"));
                    Assert.That(after.RevokedAt, Is.EqualTo(t));
                    Assert.That(after.DisabledAt, Is.EqualTo(before.DisabledAt));
                });
                break;
            case UpdateVariant.Expire:
                Assert.Multiple(() =>
                {
                    Assert.That(after.Status, Is.EqualTo("EXPIRED"));
                    Assert.That(after.ExpiresAt, Is.EqualTo(expiresAt));
                });
                break;
        }

        var expectedEventType = variant switch
        {
            UpdateVariant.PolicyChange => "ShareLinkUpdated",
            UpdateVariant.Activate => "ShareLinkActivated",
            UpdateVariant.Revoke => "ShareLinkRevoked",
            UpdateVariant.Expire => "ShareLinkExpired",
            _ => throw new ArgumentOutOfRangeException(nameof(variant)),
        };
        var message = outbox.Single();
        Assert.Multiple(() =>
        {
            Assert.That(message.EventType, Is.EqualTo(expectedEventType));
            Assert.That(message.AggregateId, Is.EqualTo(seeded.Id));
            Assert.That(message.AggregatePublicId, Is.EqualTo(seeded.PublicId));
            Assert.That(ShareLinkRepositoryAssertions.PayloadVersion(message), Is.EqualTo(4));
            Assert.That(ShareLinkRepositoryAssertions.PayloadGuid(message, "spacePublicId"),
                Is.EqualTo(spacePublicId));
            Assert.That(ShareLinkRepositoryAssertions.PayloadGuid(message, "mountPublicId"),
                Is.EqualTo(mountPublicId));
        });
        if (variant == UpdateVariant.Revoke)
        {
            Assert.That(ShareLinkRepositoryAssertions.PayloadString(message, "reason"), Is.EqualTo("DIRECT"));
        }
    }

    [Test]
    [Property("CaseId", "RP-85-DB-02")]
    public async Task UpdateAsync_WithoutActiveTransaction_ShouldThrowAndLeaveLinkAndOutboxUnchanged()
    {
        var target = await database.InsertFileAsync(database.MountId, null, "no-transaction.txt");
        var t = ShareLinkRepositoryTestData.T;
        var seeded = await data.InsertShareLinkAsync(
            target,
            ShareLinkStatus.Active,
            title: "Stored title",
            version: 3,
            createdAt: t.AddHours(-2),
            updatedAt: t.AddHours(-1));

        await using var sql = await database.OpenConnectionAsync();
        var before = await data.ReadShareLinkAsync(sql, seeded.Id);
        await using var scope = database.CreateScope();
        var read = ShareLinkRepositoryAssertions.RequireSuccess(
            await scope.ShareLinkReader.ReadAsync(database.MountId, seeded.PublicId));
        Assert.That(read, Is.Not.Null);
        var link = read!.Link;
        ShareLinkRepositoryAssertions.AssertSuccess(link.Disable(t));
        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);

        Assert.ThrowsAsync<InvalidOperationException>(
            async () => await scope.ShareLinks.UpdateAsync(link, 3));
        Assert.That(scope.Context.ChangeTracker.HasChanges(), Is.False);
        var saved = await scope.UnitOfWork.SaveChangesAsync();
        ShareLinkRepositoryAssertions.AssertSuccess(saved);
        Assert.That(saved.Value, Is.Zero);

        var after = await data.ReadShareLinkAsync(sql, seeded.Id);
        var outbox = await data.ReadOutboxAsync(sql);
        Assert.Multiple(() =>
        {
            Assert.That(after, Is.EqualTo(before));
            Assert.That(outbox, Is.Empty);
        });
    }

    [Test]
    [Property("CaseId", "RP-85-DB-01")]
    [Property("Coverage", "WriteOnly")]
    public async Task UpdateAsync_WriteOnlyPolicyChange_ShouldPersistWithoutReader()
    {
        var target = await database.InsertFileAsync(database.MountId, null, "write-only-policy.txt");
        var t = ShareLinkRepositoryTestData.T;
        var seeded = await data.InsertShareLinkAsync(
            target,
            ShareLinkStatus.Disabled,
            title: "Stored title",
            passwordHash: "password-hash-write-only",
            expiresAt: t.AddDays(2),
            allowPreview: true,
            allowDownload: false,
            maxDownloadCount: 9,
            version: 3,
            createdAt: t.AddHours(-2),
            updatedAt: t.AddHours(-1),
            disabledAt: t.AddHours(-1));
        await using var sql = await database.OpenConnectionAsync();
        var before = await data.ReadShareLinkAsync(sql, seeded.Id);
        var (spacePublicId, mountPublicId) = await data.ReadLocationAsync(sql, database.MountId);
        await using var scope = database.CreateScope();

        var saved = await scope.Executor.ExecuteAsync(async ct =>
        {
            var row = await scope.Context.ShareLinks.AsNoTracking()
                .SingleAsync(link => link.Id == seeded.Id, ct);
            var link = row.ToDomain(new ContentLocation(spacePublicId, mountPublicId));
            var changed = link.UpdatePolicy(new ShareLinkPolicy(
                Title: null,
                ExpiresAt: null,
                AllowPreview: false,
                AllowDownload: true,
                MaxDownloadCount: null), t, removePassword: true);
            if (changed.IsFailed) return Result.Fail<int>(changed.Errors);
            var registered = await scope.ShareLinks.UpdateAsync(link, 3, ct);
            if (registered.IsFailed) return Result.Fail<int>(registered.Errors);
            return await scope.UnitOfWork.SaveChangesAsync(ct);
        });
        ShareLinkRepositoryAssertions.AssertSuccess(saved);

        var after = await data.ReadShareLinkAsync(sql, seeded.Id);
        var outbox = await data.ReadOutboxAsync(sql);
        Assert.Multiple(() =>
        {
            Assert.That(after, Is.EqualTo(before with
            {
                Title = null,
                PasswordHash = null,
                AllowPreview = false,
                AllowDownload = true,
                ExpiresAt = null,
                MaxDownloadCount = null,
                Version = 4,
                UpdatedAt = t,
            }));
            Assert.That(outbox, Has.Count.EqualTo(1));
            Assert.That(outbox[0].EventType, Is.EqualTo("ShareLinkUpdated"));
            Assert.That(ShareLinkRepositoryAssertions.PayloadVersion(outbox[0]), Is.EqualTo(4));
            Assert.That(ShareLinkRepositoryAssertions.PayloadGuid(outbox[0], "spacePublicId"),
                Is.EqualTo(spacePublicId));
            Assert.That(ShareLinkRepositoryAssertions.PayloadGuid(outbox[0], "mountPublicId"),
                Is.EqualTo(mountPublicId));
        });
    }

    [Test]
    [Property("CaseId", "RP-85-DB-02")]
    [Property("Coverage", "WriteOnly")]
    public async Task UpdateAsync_WriteOnlyWithoutTransaction_ShouldThrowBeforeStagingChanges()
    {
        var target = await database.InsertFileAsync(database.MountId, null, "write-only-no-transaction.txt");
        var t = ShareLinkRepositoryTestData.T;
        var seeded = await data.InsertShareLinkAsync(
            target,
            ShareLinkStatus.Active,
            title: "Stored title",
            version: 3,
            createdAt: t.AddHours(-2),
            updatedAt: t.AddHours(-1));
        await using var sql = await database.OpenConnectionAsync();
        var before = await data.ReadShareLinkAsync(sql, seeded.Id);
        var (spacePublicId, mountPublicId) = await data.ReadLocationAsync(sql, database.MountId);
        await using var scope = database.CreateScope();
        var row = await scope.Context.ShareLinks.AsNoTracking()
            .SingleAsync(link => link.Id == seeded.Id);
        var link = row.ToDomain(new ContentLocation(spacePublicId, mountPublicId));
        ShareLinkRepositoryAssertions.AssertSuccess(link.Disable(t));

        Assert.ThrowsAsync<InvalidOperationException>(
            async () => await scope.ShareLinks.UpdateAsync(link, 3));
        Assert.That(scope.Context.ChangeTracker.HasChanges(), Is.False);
        var saved = await scope.UnitOfWork.SaveChangesAsync();
        ShareLinkRepositoryAssertions.AssertSuccess(saved);
        var after = await data.ReadShareLinkAsync(sql, seeded.Id);
        var outbox = await data.ReadOutboxAsync(sql);
        Assert.Multiple(() =>
        {
            Assert.That(saved.Value, Is.Zero);
            Assert.That(after, Is.EqualTo(before));
            Assert.That(outbox, Is.Empty);
        });
    }
}
