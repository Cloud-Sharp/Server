using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Common.Tokens;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Infrastructure.Tests.Persistence.Repositories.Files;
using FluentResults;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.ShareLinks;

/// <summary>RP-86·87 IShareLinkAccessReader의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Category("Integration")]
[Category("ShareLinkRepositoryContract")]
[NonParallelizable]
public sealed class ShareLinkAccessReaderIntegrationTests
{
    private static readonly ShareLinkAccessState[] AccessVariants =
        Enum.GetValues<ShareLinkAccessState>().Where(state => state != ShareLinkAccessState.Baseline).ToArray();

    private static readonly ShareLinkAccessState[] AllAccessStates = Enum.GetValues<ShareLinkAccessState>();

    private readonly FolderRepositoryTestDatabase database = new("cloudsharp_share_link_access_reader");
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
    [Property("CaseId", "RP-86-DB-01")]
    public async Task FindByTokenHashAsync_ShouldReturnFolderSnapshotAncestorsAndSingleCommand()
    {
        var t = ShareLinkRepositoryTestData.T;
        var root = await database.InsertFolderAsync(database.MountId, null, "R");
        var parent = await database.InsertFolderAsync(database.MountId, root.Id, "P");
        var shared = await database.InsertFolderAsync(database.MountId, parent.Id, "D");
        var child = await database.InsertFolderAsync(database.MountId, shared.Id, "C");
        var sharedLink = await data.InsertShareLinkAsync(
            shared,
            ShareLinkStatus.Active,
            title: "Shared folder",
            passwordHash: "password-hash-rp86-01",
            expiresAt: t.AddDays(2),
            allowPreview: true,
            allowDownload: false,
            maxDownloadCount: 5,
            downloadAttemptCount: 7,
            downloadCompletedCount: 3,
            version: 3,
            createdAt: t.AddHours(-2),
            updatedAt: t.AddHours(-1),
            lastAccessedAt: t.AddMinutes(-30));
        var rootLink = await data.InsertShareLinkAsync(
            root,
            ShareLinkStatus.Active,
            createdAt: t.AddHours(-1),
            updatedAt: t.AddHours(-1));

        await using var sql = await database.OpenConnectionAsync();
        var sharedRow = await data.ReadShareLinkAsync(sql, sharedLink.Id);
        var rootRow = await data.ReadShareLinkAsync(sql, rootLink.Id);
        var rootEntry = await FolderRepositoryAssertions.ReadEntryAsync(sql, root.Id);
        var parentEntry = await FolderRepositoryAssertions.ReadEntryAsync(sql, parent.Id);
        var sharedEntry = await FolderRepositoryAssertions.ReadEntryAsync(sql, shared.Id);
        var (spacePublicId, mountPublicId) = await data.ReadLocationAsync(sql, database.MountId);
        await using var scope = database.CreateScope();
        using var recorder = new NpgsqlCommandRecorder();

        var sharedSnapshot = await ReadByTokenAsync(scope, recorder, sharedLink.TokenHash);
        var rootSnapshot = await ReadByTokenAsync(scope, recorder, rootLink.TokenHash);

        Assert.Multiple(() =>
        {
            Assert.That(sharedSnapshot, Is.Not.Null);
            Assert.That(rootSnapshot, Is.Not.Null);
            Assert.That(sharedSnapshot!.Ancestors.Select(ancestor => ancestor.Id),
                Is.EqualTo(new[] { parent.Id, root.Id }));
            Assert.That(sharedSnapshot.Ancestors.Select(ancestor => ancestor.Id),
                Does.Not.Contain(shared.Id).And.Not.Contain(child.Id));
            Assert.That(rootSnapshot!.Ancestors, Is.Empty);
            Assert.That(sharedSnapshot.File, Is.Null);
            Assert.That(rootSnapshot.File, Is.Null);
        });
        ShareLinkRepositoryAssertions.AssertAccessSnapshotMatchesRows(
            sharedSnapshot!,
            sharedRow,
            SpaceStatus.Active,
            MountStatus.Active,
            sharedEntry,
            [parentEntry, rootEntry],
            fileRows: null,
            spacePublicId,
            mountPublicId);
        ShareLinkRepositoryAssertions.AssertAccessSnapshotMatchesRows(
            rootSnapshot!,
            rootRow,
            SpaceStatus.Active,
            MountStatus.Active,
            rootEntry,
            [],
            fileRows: null,
            spacePublicId,
            mountPublicId);
        ShareLinkRepositoryAssertions.AssertNoTracking(scope);
    }

    [Test]
    [Property("CaseId", "RP-86-DB-02")]
    public async Task FindByTokenHashAsync_ShouldMapFileSnapshotAndFileSpecificAncestors()
    {
        var t = ShareLinkRepositoryTestData.T;
        var parent = await database.InsertFolderAsync(database.MountId, null, "P");
        var releasedAt = t.AddHours(1);
        var fileF = await database.InsertFileAsync(
            database.MountId,
            parent.Id,
            "malicious.bin",
            version: 7,
            scanStatus: FileScanStatus.Malicious,
            storageProvider: "s3",
            storageObjectKey: "objects/malicious.bin",
            sizeBytes: 12345,
            mimeType: "application/octet-stream",
            sha256Checksum: new string('a', 64),
            malwareReleasedAt: releasedAt);
        var fileG = await database.InsertFileAsync(
            database.MountId,
            null,
            "passed.txt",
            version: 4,
            scanStatus: FileScanStatus.Passed,
            storageProvider: "local",
            storageObjectKey: "objects/passed.txt",
            sizeBytes: 512,
            mimeType: "text/plain");
        var linkF = await data.InsertShareLinkAsync(fileF);
        var linkG = await data.InsertShareLinkAsync(fileG);

        await using var sql = await database.OpenConnectionAsync();
        var rowF = await data.ReadShareLinkAsync(sql, linkF.Id);
        var rowG = await data.ReadShareLinkAsync(sql, linkG.Id);
        var entryF = await FolderRepositoryAssertions.ReadEntryAsync(sql, fileF.Id);
        var entryG = await FolderRepositoryAssertions.ReadEntryAsync(sql, fileG.Id);
        var entryP = await FolderRepositoryAssertions.ReadEntryAsync(sql, parent.Id);
        var fileRowsF = await FileRepositoryAssertions.ReadRowsAsync(sql, fileF.Id);
        var fileRowsG = await FileRepositoryAssertions.ReadRowsAsync(sql, fileG.Id);
        var (spacePublicId, mountPublicId) = await data.ReadLocationAsync(sql, database.MountId);
        await using var scope = database.CreateScope();

        var snapshotF = ShareLinkRepositoryAssertions.RequireSuccess(
            await scope.ShareLinkAccess.FindByTokenHashAsync(TokenHash.Reconstitute(linkF.TokenHash)));
        var snapshotG = ShareLinkRepositoryAssertions.RequireSuccess(
            await scope.ShareLinkAccess.FindByTokenHashAsync(TokenHash.Reconstitute(linkG.TokenHash)));

        Assert.That(snapshotF, Is.Not.Null);
        Assert.That(snapshotG, Is.Not.Null);
        ShareLinkRepositoryAssertions.AssertAccessSnapshotMatchesRows(
            snapshotF!,
            rowF,
            SpaceStatus.Active,
            MountStatus.Active,
            entryF,
            [entryP],
            fileRowsF,
            spacePublicId,
            mountPublicId);
        ShareLinkRepositoryAssertions.AssertAccessSnapshotMatchesRows(
            snapshotG!,
            rowG,
            SpaceStatus.Active,
            MountStatus.Active,
            entryG,
            [],
            fileRowsG,
            spacePublicId,
            mountPublicId);
        Assert.Multiple(() =>
        {
            Assert.That(snapshotF!.Target.PublicId, Is.EqualTo(fileF.PublicId));
            Assert.That(snapshotF.Target.Name, Is.EqualTo("malicious.bin"));
            Assert.That(snapshotF.Target.Status, Is.EqualTo(ContentLifecycleStatus.Active));
            Assert.That(snapshotF.File!.ScanStatus, Is.EqualTo(FileScanStatus.Malicious));
            Assert.That(snapshotF.File.MalwareReleasedAt, Is.EqualTo(releasedAt));
            Assert.That(snapshotF.Ancestors.Select(ancestor => ancestor.Id), Is.EqualTo(new[] { parent.Id }));
            Assert.That(snapshotG!.Ancestors, Is.Empty);
            Assert.That(snapshotG.File!.ScanStatus, Is.EqualTo(FileScanStatus.Passed));
        });
    }

    [TestCaseSource(nameof(AccessVariants))]
    [Property("CaseId", "RP-86-DB-03")]
    public async Task FindByTokenHashAsync_ShouldReturnStoredStatesWithoutFiltering(ShareLinkAccessState state)
    {
        var seeded = await data.SeedAccessStateAsync(state);
        await using var sql = await database.OpenConnectionAsync();
        var linkRow = await data.ReadShareLinkAsync(sql, seeded.Link.Id);
        var targetEntry = await FolderRepositoryAssertions.ReadEntryAsync(sql, seeded.Target.Id);
        var parentEntry = await FolderRepositoryAssertions.ReadEntryAsync(sql, seeded.Parent.Id);
        var rootEntry = await FolderRepositoryAssertions.ReadEntryAsync(sql, seeded.Root.Id);
        var fileRows = await FileRepositoryAssertions.ReadRowsAsync(sql, seeded.Target.Id);
        var (spacePublicId, mountPublicId) = await data.ReadLocationAsync(sql, database.MountId);
        var expected = ExpectedStatuses(state);
        Assert.Multiple(() =>
        {
            Assert.That(linkRow.Status, Is.EqualTo(ShareLinkRepositoryTestData.Label(expected.LinkStatus)));
            Assert.That(targetEntry.LifecycleStatus,
                Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(expected.TargetStatus)));
        });
        await using var scope = database.CreateScope();

        var snapshot = ShareLinkRepositoryAssertions.RequireSuccess(
            await scope.ShareLinkAccess.FindByTokenHashAsync(TokenHash.Reconstitute(seeded.Link.TokenHash)));

        Assert.That(snapshot, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(snapshot!.Link.Status, Is.EqualTo(expected.LinkStatus));
            Assert.That(snapshot.SpaceStatus, Is.EqualTo(expected.SpaceStatus));
            Assert.That(snapshot.MountStatus, Is.EqualTo(expected.MountStatus));
            Assert.That(snapshot.Target.Status, Is.EqualTo(expected.TargetStatus));
            Assert.That(snapshot.Ancestors.Select(ancestor => ancestor.Status),
                Is.EqualTo(new[] { expected.ParentStatus, expected.RootStatus }));
        });
        ShareLinkRepositoryAssertions.AssertAccessSnapshotMatchesRows(
            snapshot!,
            linkRow,
            expected.SpaceStatus,
            expected.MountStatus,
            targetEntry,
            [parentEntry, rootEntry],
            fileRows,
            spacePublicId,
            mountPublicId);
    }

    [Test]
    [Property("CaseId", "RP-86-DB-04")]
    public async Task FindByTokenHashAsync_ShouldMatchTokenHashCaseSensitivelyAndReturnNullWhenAbsent()
    {
        var target = await database.InsertFileAsync(database.MountId, null, "case-target.txt");
        const string storedHash = "AbCdEf0123456789abcdefABCDEF";
        var seeded = await data.InsertShareLinkAsync(target, tokenHash: storedHash);
        await using var scope = database.CreateScope();

        var missing = await scope.ShareLinkAccess.FindByTokenHashAsync(
            TokenHash.Reconstitute("ZzYyXx9876543210fedcbaFEDCBA"));
        var differentCase = await scope.ShareLinkAccess.FindByTokenHashAsync(
            TokenHash.Reconstitute("aBcDeF0123456789abcdefABCDEF"));

        Assert.Multiple(() =>
        {
            Assert.That(missing.IsSuccess, Is.True, missing.ToString());
            Assert.That(missing.Value, Is.Null);
            Assert.That(differentCase.IsSuccess, Is.True, differentCase.ToString());
            Assert.That(differentCase.Value, Is.Null);
        });
    }

    [Test]
    [Property("CaseId", "RP-86-DB-05")]
    public async Task FindByTokenHashAsync_ShouldAcceptHundredAncestorsAndBoundBrokenChainsWithoutSecrets()
    {
        var chain100 = await database.InsertFolderChainAsync(database.MountId, null, 100);
        var file100 = await database.InsertFileAsync(database.MountId, chain100[^1].Id, "file-100.txt");
        var link100 = await data.InsertShareLinkAsync(
            file100, tokenHash: "token-hash-rp86-05-100", passwordHash: "password-hash-rp86-05-100");

        var chain101 = await database.InsertFolderChainAsync(database.MountId, null, 101);
        var file101 = await database.InsertFileAsync(database.MountId, chain101[^1].Id, "file-101.txt");
        var folder101 = await database.InsertFolderAsync(database.MountId, chain101[^1].Id, "folder-101");
        var link101File = await data.InsertShareLinkAsync(
            file101, tokenHash: "token-hash-rp86-05-101f", passwordHash: "password-hash-rp86-05-101f");
        var link101Folder = await data.InsertShareLinkAsync(
            folder101, tokenHash: "token-hash-rp86-05-101d", passwordHash: "password-hash-rp86-05-101d");

        var (cycleFirst, _) = await database.InsertFolderCycleAsync(database.MountId);
        var cycleFile = await database.InsertFileAsync(database.MountId, cycleFirst.Id, "cycle-file.txt");
        var linkCycleFile = await data.InsertShareLinkAsync(
            cycleFile, tokenHash: "token-hash-rp86-05-cf", passwordHash: "password-hash-rp86-05-cf");
        var linkCycleFolder = await data.InsertShareLinkAsync(
            cycleFirst, tokenHash: "token-hash-rp86-05-cd", passwordHash: "password-hash-rp86-05-cd");

        var secrets = new[]
        {
            "token-hash-rp86-05-100", "password-hash-rp86-05-100",
            "token-hash-rp86-05-101f", "password-hash-rp86-05-101f",
            "token-hash-rp86-05-101d", "password-hash-rp86-05-101d",
            "token-hash-rp86-05-cf", "password-hash-rp86-05-cf",
            "token-hash-rp86-05-cd", "password-hash-rp86-05-cd",
        };
        await using var sql = await database.OpenConnectionAsync();
        var file100Rows = await FileRepositoryAssertions.ReadRowsAsync(sql, file100.Id);
        var chain100Entries = (await FolderRepositoryAssertions.ReadEntriesAsync(
            sql, chain100.Select(entry => entry.Id))).ToDictionary(entry => entry.Id);
        var expectedAncestorRows = chain100.Reverse().Select(entry => chain100Entries[entry.Id]).ToArray();
        await using var scope = database.CreateScope();
        database.Logs.Clear();

        var snapshot100 = ShareLinkRepositoryAssertions.RequireSuccess(
            await scope.ShareLinkAccess.FindByTokenHashAsync(TokenHash.Reconstitute(link100.TokenHash))
                .WaitAsync(FolderRepositoryTestDatabase.Timeout));
        Assert.That(snapshot100, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(snapshot100!.Ancestors, Has.Count.EqualTo(100));
            Assert.That(snapshot100.Ancestors.Select(ancestor => ancestor.Id),
                Is.EqualTo(expectedAncestorRows.Select(row => row.Id)));
        });
        for (var index = 0; index < expectedAncestorRows.Length; index++)
        {
            ShareLinkRepositoryAssertions.AssertAncestorMatchesRow(
                snapshot100!.Ancestors[index], expectedAncestorRows[index]);
        }
        Assert.That(snapshot100!.File, Is.Not.Null);
        FileRepositoryAssertions.AssertMatchesRow(snapshot100.File!, file100Rows);

        var brokenLinks = new[] { link101File, link101Folder, linkCycleFile, linkCycleFolder };
        foreach (var broken in brokenLinks)
        {
            using var timeout = new CancellationTokenSource(FolderRepositoryTestDatabase.Timeout);
            var exception = Assert.ThrowsAsync<InvalidOperationException>(() =>
                scope.ShareLinkAccess.FindByTokenHashAsync(TokenHash.Reconstitute(broken.TokenHash), timeout.Token)
                    .WaitAsync(FolderRepositoryTestDatabase.Timeout));
            Assert.That(exception!.Message, Is.Not.Null);
            foreach (var secret in secrets)
            {
                Assert.That(exception.Message, Does.Not.Contain(secret),
                    $"Exception for {broken.PublicId} leaked a secret.");
            }
        }

        var logs = database.Logs.Messages;
        foreach (var secret in secrets)
        {
            Assert.That(logs.Any(line => line.Contains(secret)), Is.False,
                $"Captured logs leaked secret '{secret}'.");
        }
    }

    [TestCaseSource(nameof(AllAccessStates))]
    [Property("CaseId", "RP-87-DB-01")]
    public async Task FindByIdAsync_ShouldMapSnapshotsAndMatchTokenLookupAcrossStateVariants(
        ShareLinkAccessState state)
    {
        if (state == ShareLinkAccessState.Baseline)
        {
            await AssertBaselineByIdAsync();
            return;
        }

        var seeded = await data.SeedAccessStateAsync(state);
        await using var sql = await database.OpenConnectionAsync();
        var linkRow = await data.ReadShareLinkAsync(sql, seeded.Link.Id);
        var targetEntry = await FolderRepositoryAssertions.ReadEntryAsync(sql, seeded.Target.Id);
        var parentEntry = await FolderRepositoryAssertions.ReadEntryAsync(sql, seeded.Parent.Id);
        var rootEntry = await FolderRepositoryAssertions.ReadEntryAsync(sql, seeded.Root.Id);
        var fileRows = await FileRepositoryAssertions.ReadRowsAsync(sql, seeded.Target.Id);
        var (spacePublicId, mountPublicId) = await data.ReadLocationAsync(sql, database.MountId);
        var expected = ExpectedStatuses(state);
        await using var scope = database.CreateScope();
        using var recorder = new NpgsqlCommandRecorder();

        var tokenSnapshot = await ReadByTokenAsync(scope, recorder, seeded.Link.TokenHash);
        var idSnapshot = await ReadByIdAsync(scope, recorder, seeded.Link.Id);

        Assert.Multiple(() =>
        {
            Assert.That(tokenSnapshot, Is.Not.Null);
            Assert.That(idSnapshot, Is.Not.Null);
            Assert.That(tokenSnapshot!.Link.Status, Is.EqualTo(expected.LinkStatus));
            Assert.That(tokenSnapshot.SpaceStatus, Is.EqualTo(expected.SpaceStatus));
            Assert.That(tokenSnapshot.MountStatus, Is.EqualTo(expected.MountStatus));
            Assert.That(tokenSnapshot.Target.Status, Is.EqualTo(expected.TargetStatus));
            Assert.That(tokenSnapshot.Ancestors.Select(ancestor => ancestor.Status),
                Is.EqualTo(new[] { expected.ParentStatus, expected.RootStatus }));
        });
        ShareLinkRepositoryAssertions.AssertAccessSnapshotMatchesRows(
            tokenSnapshot!,
            linkRow,
            expected.SpaceStatus,
            expected.MountStatus,
            targetEntry,
            [parentEntry, rootEntry],
            fileRows,
            spacePublicId,
            mountPublicId);
        ShareLinkRepositoryAssertions.AssertAccessSnapshotsEquivalent(tokenSnapshot!, idSnapshot!);
        ShareLinkRepositoryAssertions.AssertNoTracking(scope);
    }

    [Test]
    [Property("CaseId", "RP-87-DB-02")]
    public async Task FindByIdAsync_ShouldReturnFreshSnapshotAfterCompetingCommitInSameScope()
    {
        var t = ShareLinkRepositoryTestData.T;
        var parent = await database.InsertFolderAsync(database.MountId, null, "P");
        var shared = await database.InsertFolderAsync(database.MountId, parent.Id, "D");
        var seeded = await data.InsertShareLinkAsync(
            shared,
            ShareLinkStatus.Active,
            title: "Before policy",
            allowPreview: false,
            allowDownload: true,
            maxDownloadCount: 5,
            downloadAttemptCount: 2,
            downloadCompletedCount: 0,
            version: 3,
            createdAt: t.AddHours(-2),
            updatedAt: t.AddHours(-2));
        const int newCompleted = 2;

        await using var scopeA = database.CreateScope();
        var first = ShareLinkRepositoryAssertions.RequireSuccess(
            await scopeA.ShareLinkAccess.FindByIdAsync(seeded.Id));
        Assert.That(first, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(first!.Link.Version, Is.EqualTo(3));
            Assert.That(first.Link.DownloadCompletedCount, Is.Zero);
            Assert.That(first.Link.Policy.Title, Is.EqualTo("Before policy"));
            Assert.That(first.Ancestors.Single().Status, Is.EqualTo(ContentLifecycleStatus.Active));
            Assert.That(first.File, Is.Null);
        });

        await using var scopeB = database.CreateScope();
        var committed = await scopeB.Executor.ExecuteAsync(async ct =>
        {
            var read = await scopeB.ShareLinkAccess.FindByIdAsync(seeded.Id, ct);
            if (read.IsFailed) return Result.Fail(read.Errors);
            if (read.Value is null) return Result.Fail("The share link was not found.");
            var link = read.Value.Link;
            var changed = link.UpdatePolicy(
                link.Policy with { Title = "After policy", AllowPreview = true, MaxDownloadCount = 10 },
                t);
            if (changed.IsFailed) return changed;
            var registered = await scopeB.ShareLinks.UpdateAsync(link, 3, ct);
            if (registered.IsFailed) return registered;
            await scopeB.ExecuteSqlAsync(
                "UPDATE share_links SET download_completed_count = @Completed WHERE id = @Id",
                new { Completed = newCompleted, seeded.Id }, ct);
            await scopeB.ExecuteSqlAsync("""
                UPDATE directory_entries
                SET lifecycle_status = 'TRASHING'::content_lifecycle_status_t,
                    version = version + 1, updated_at = @At
                WHERE id = @Id
                """, new { At = t, parent.Id }, ct);
            var saved = await scopeB.UnitOfWork.SaveChangesAsync(ct);
            return saved.IsSuccess ? Result.Ok() : Result.Fail(saved.Errors);
        });
        ShareLinkRepositoryAssertions.AssertSuccess(committed);

        var second = ShareLinkRepositoryAssertions.RequireSuccess(
            await scopeA.ShareLinkAccess.FindByIdAsync(seeded.Id));
        Assert.That(second, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(second!.Link.Version, Is.EqualTo(4));
            Assert.That(second.Link.Policy.Title, Is.EqualTo("After policy"));
            Assert.That(second.Link.AllowPreview, Is.True);
            Assert.That(second.Link.DownloadCompletedCount, Is.EqualTo(newCompleted));
            Assert.That(second.Ancestors.Single().Status, Is.EqualTo(ContentLifecycleStatus.Trashing));
            Assert.That(first!.Link.Version, Is.EqualTo(3));
            Assert.That(first.Link.DownloadCompletedCount, Is.Zero);
            Assert.That(first.Ancestors.Single().Status, Is.EqualTo(ContentLifecycleStatus.Active));
        });
    }

    private async Task AssertBaselineByIdAsync()
    {
        var t = ShareLinkRepositoryTestData.T;
        var parent = await database.InsertFolderAsync(database.MountId, null, "P");
        var fileF = await database.InsertFileAsync(
            database.MountId,
            parent.Id,
            "baseline-file.bin",
            version: 5,
            scanStatus: FileScanStatus.Malicious,
            storageProvider: "s3",
            storageObjectKey: "objects/baseline-file.bin",
            sizeBytes: 2048,
            mimeType: "application/octet-stream",
            sha256Checksum: new string('b', 64),
            malwareReleasedAt: t.AddHours(1));
        var folderD = await database.InsertFolderAsync(database.MountId, parent.Id, "D");
        var fileLink = await data.InsertShareLinkAsync(
            fileF,
            ShareLinkStatus.Revoked,
            title: "Revoked file link",
            version: 4,
            createdAt: t.AddHours(-2),
            updatedAt: t.AddHours(-1),
            revokedAt: t.AddHours(-1));
        var folderLink = await data.InsertShareLinkAsync(
            folderD,
            ShareLinkStatus.Active,
            title: "Folder link",
            version: 2,
            createdAt: t.AddHours(-2),
            updatedAt: t.AddHours(-2));

        await using var sql = await database.OpenConnectionAsync();
        var fileLinkRow = await data.ReadShareLinkAsync(sql, fileLink.Id);
        var folderLinkRow = await data.ReadShareLinkAsync(sql, folderLink.Id);
        var fileEntry = await FolderRepositoryAssertions.ReadEntryAsync(sql, fileF.Id);
        var folderEntry = await FolderRepositoryAssertions.ReadEntryAsync(sql, folderD.Id);
        var parentEntry = await FolderRepositoryAssertions.ReadEntryAsync(sql, parent.Id);
        var fileRows = await FileRepositoryAssertions.ReadRowsAsync(sql, fileF.Id);
        var (spacePublicId, mountPublicId) = await data.ReadLocationAsync(sql, database.MountId);
        var missingId = Math.Max(fileLink.Id, folderLink.Id) + 1000;
        await using var scope = database.CreateScope();
        using var recorder = new NpgsqlCommandRecorder();

        var fileSnapshot = await ReadByIdAsync(scope, recorder, fileLink.Id);
        var folderSnapshot = await ReadByIdAsync(scope, recorder, folderLink.Id);
        recorder.Clear();
        var missing = await scope.ShareLinkAccess.FindByIdAsync(missingId);
        Assert.Multiple(() =>
        {
            Assert.That(recorder.CommandCount, Is.EqualTo(1));
            Assert.That(recorder.Statements, Has.Count.EqualTo(1));
        });

        Assert.Multiple(() =>
        {
            Assert.That(fileSnapshot, Is.Not.Null);
            Assert.That(folderSnapshot, Is.Not.Null);
            Assert.That(missing.IsSuccess, Is.True, missing.ToString());
            Assert.That(missing.Value, Is.Null);
            Assert.That(folderSnapshot!.File, Is.Null);
            Assert.That(fileSnapshot!.File, Is.Not.Null);
        });
        ShareLinkRepositoryAssertions.AssertAccessSnapshotMatchesRows(
            fileSnapshot!,
            fileLinkRow,
            SpaceStatus.Active,
            MountStatus.Active,
            fileEntry,
            [parentEntry],
            fileRows,
            spacePublicId,
            mountPublicId);
        ShareLinkRepositoryAssertions.AssertAccessSnapshotMatchesRows(
            folderSnapshot!,
            folderLinkRow,
            SpaceStatus.Active,
            MountStatus.Active,
            folderEntry,
            [parentEntry],
            fileRows: null,
            spacePublicId,
            mountPublicId);
        ShareLinkRepositoryAssertions.AssertNoTracking(scope);
    }

    private async Task<ShareLinkAccessSnapshot?> ReadByTokenAsync(
        FolderRepositoryScope scope, NpgsqlCommandRecorder recorder, string tokenHash)
    {
        recorder.Clear();
        var result = await scope.ShareLinkAccess.FindByTokenHashAsync(TokenHash.Reconstitute(tokenHash));
        Assert.Multiple(() =>
        {
            Assert.That(recorder.CommandCount, Is.EqualTo(1), result.ToString());
            Assert.That(recorder.Statements, Has.Count.EqualTo(1), result.ToString());
        });
        return ShareLinkRepositoryAssertions.RequireSuccess(result);
    }

    private async Task<ShareLinkAccessSnapshot?> ReadByIdAsync(
        FolderRepositoryScope scope, NpgsqlCommandRecorder recorder, long shareLinkId)
    {
        recorder.Clear();
        var result = await scope.ShareLinkAccess.FindByIdAsync(shareLinkId);
        Assert.Multiple(() =>
        {
            Assert.That(recorder.CommandCount, Is.EqualTo(1), result.ToString());
            Assert.That(recorder.Statements, Has.Count.EqualTo(1), result.ToString());
        });
        return ShareLinkRepositoryAssertions.RequireSuccess(result);
    }

    private static (
        ShareLinkStatus LinkStatus,
        SpaceStatus SpaceStatus,
        MountStatus MountStatus,
        ContentLifecycleStatus TargetStatus,
        ContentLifecycleStatus ParentStatus,
        ContentLifecycleStatus RootStatus) ExpectedStatuses(ShareLinkAccessState state) =>
        (
            state switch
            {
                ShareLinkAccessState.DisabledLink => ShareLinkStatus.Disabled,
                ShareLinkAccessState.RevokedLink => ShareLinkStatus.Revoked,
                ShareLinkAccessState.ExpiredLink => ShareLinkStatus.Expired,
                _ => ShareLinkStatus.Active,
            },
            state switch
            {
                ShareLinkAccessState.SpaceArchived => SpaceStatus.Archived,
                ShareLinkAccessState.SpaceDeleting => SpaceStatus.Deleting,
                ShareLinkAccessState.SpaceDeleted => SpaceStatus.Deleted,
                _ => SpaceStatus.Active,
            },
            state == ShareLinkAccessState.MountArchived ? MountStatus.Archived : MountStatus.Active,
            state switch
            {
                ShareLinkAccessState.TargetTrashed => ContentLifecycleStatus.Trashed,
                ShareLinkAccessState.TargetPurged => ContentLifecycleStatus.Purged,
                _ => ContentLifecycleStatus.Active,
            },
            ContentLifecycleStatus.Active,
            state == ShareLinkAccessState.TopAncestorTrashing
                ? ContentLifecycleStatus.Trashing
                : ContentLifecycleStatus.Active);
}
