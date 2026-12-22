using System.Text.Json;
using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Core.UseCases.Trash;
using Dapper;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;
using static CloudSharp.Infrastructure.Tests.Persistence.Repositories.FolderRepositoryAssertions;
using static CloudSharp.Infrastructure.Tests.Persistence.Repositories.FolderRepositoryTestDatabase;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Trash;

/// <summary>RP-78~79 ITrashOperationAuditWriter의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class TrashOperationAuditWriterIntegrationTests
{
    private static readonly HashSet<string> ForbiddenMetadataKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "token", "accessToken", "tokenHash", "password", "passwordHash",
        "authorization", "authorizationHeader", "content", "fileContent", "body", "rawBody", "secret",
    };

    private const string RestartReason = "operator verified restart reason";

    private readonly FolderRepositoryTestDatabase database = new("cloudsharp_trash_audit_writer");
    private TrashRepositoryTestData data = null!;

    [OneTimeSetUp]
    public async Task StartAsync()
    {
        await database.StartAsync();
        data = new TrashRepositoryTestData(database);
        await data.EnsureAuditSchemaAsync();
    }

    [SetUp]
    public async Task ResetAsync()
    {
        await database.ResetAsync();
        await data.TruncateAuditAsync();
    }

    [OneTimeTearDown]
    public async Task StopAsync() => await database.DisposeAsync();

    [TestCase(TrashOperationType.Trash, false)]
    [TestCase(TrashOperationType.Trash, true)]
    [TestCase(TrashOperationType.Purge, false)]
    [TestCase(TrashOperationType.Purge, true)]
    [Explicit("Pending trash repository implementation.")]
    [Category("TrashRepositoryPendingContract")]
    [Property("CaseId", "RP-78-DB-01")]
    public async Task RecordRequestAsync_ShouldAppendUserAuditOnlyWhenUnitOfWorkSaves(
        TrashOperationType type,
        bool folder)
    {
        var ids = await ReadIdentifiersAsync();
        var root = await SeedRequestRootAsync(type, folder);
        var now = UpdatedAt;
        await using var scope = database.CreateScope();
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();
        var (snapshot, operationId) = await StageOperationAsync(
            scope, type, database.MountId, root, ToTargetType(folder), UserId, now,
            new ContentLocation(ids.SpacePublicId, ids.MountPublicId));
        await StageRootTransitionAsync(scope, database.MountId, folder, root, type, operationId, now);

        AssertSuccess(await scope.TrashAudit.RecordRequestAsync(snapshot));

        Assert.That(await CountAsync(scope, "audit_events"), Is.Zero);
        AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());
        await transaction.CommitAsync();

        await using var verify = await database.OpenConnectionAsync();
        var operationCount = await verify.ExecuteScalarAsync<int>(
            "SELECT COUNT(*)::int FROM trash_operations WHERE public_id = @PublicId",
            new { snapshot.PublicId });
        var requestedCount = await verify.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)::int FROM outbox_events
            WHERE event_type = 'TrashOperationRequested' AND aggregate_public_id = @PublicId
            """, new { snapshot.PublicId });
        var outboxCount = await verify.ExecuteScalarAsync<int>("SELECT COUNT(*)::int FROM outbox_events");
        var auditRows = await TrashRepositoryTestData.ReadAuditRowsAsync(verify);
        Assert.Multiple(() =>
        {
            Assert.That(operationCount, Is.EqualTo(1));
            Assert.That(requestedCount, Is.EqualTo(1));
            Assert.That(outboxCount, Is.EqualTo(1), "Audit recording must not create another outbox message.");
            Assert.That(auditRows, Has.Count.EqualTo(1));
        });
        var audit = auditRows.Single();
        AssertNewSuccessfulAudit(audit, "USER", UserId, ids.OwnerUserPublicId, SpaceId, ids.SpacePublicId);
        AssertAuditReferences(audit, snapshot, ids.SpacePublicId, ids.MountPublicId);
    }

    [Test]
    [Explicit("Pending trash repository implementation.")]
    [Category("TrashRepositoryPendingContract")]
    [Property("CaseId", "RP-78-DB-02")]
    public async Task RecordRequestAsync_ShouldRecordSystemPurgeWithResolvedSpaceAndMount()
    {
        var ids = await ReadIdentifiersAsync();
        var target = await database.InsertFileAsync(
            database.MountId, null, "purge-target.txt", status: ContentLifecycleStatus.Trashed);
        var now = UpdatedAt;
        await using var scope = database.CreateScope();
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();
        var (snapshot, _) = await StageOperationAsync(
            scope, TrashOperationType.Purge, database.MountId, target, TrashOperationTargetType.File,
            requestedByUserId: null, now, location: default);

        AssertSuccess(await scope.TrashAudit.RecordRequestAsync(snapshot));
        AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());
        await transaction.CommitAsync();

        await using var verify = await database.OpenConnectionAsync();
        var auditRows = await TrashRepositoryTestData.ReadAuditRowsAsync(verify);
        Assert.That(auditRows, Has.Count.EqualTo(1));
        var audit = auditRows.Single();
        AssertNewSuccessfulAudit(audit, "SYSTEM", null, null, SpaceId, ids.SpacePublicId);
        Assert.Multiple(() =>
        {
            Assert.That(audit.ActorUserId, Is.Null);
            Assert.That(audit.ActorPublicId, Is.Null);
        });
        AssertAuditReferences(audit, snapshot, ids.SpacePublicId, ids.MountPublicId);
    }

    [Test]
    [Explicit("Pending trash repository implementation.")]
    [Category("TrashRepositoryPendingContract")]
    [Property("CaseId", "RP-78-DB-03")]
    public async Task RecordRequestAsync_WhenTransactionRollsBack_ShouldLeaveRootAndNoAuditWorkOrOutbox()
    {
        var ids = await ReadIdentifiersAsync();
        var root = await SeedRequestRootAsync(TrashOperationType.Trash, folder: false);
        await using var beforeConnection = await database.OpenConnectionAsync();
        var rootBefore = await FolderRepositoryAssertions.ReadEntryAsync(beforeConnection, root.Id);
        var now = UpdatedAt;
        await using (var scope = database.CreateScope())
        {
            await using var transaction = await scope.Context.Database.BeginTransactionAsync();
            var (snapshot, operationId) = await StageOperationAsync(
                scope, TrashOperationType.Trash, database.MountId, root, TrashOperationTargetType.File,
                UserId, now, new ContentLocation(ids.SpacePublicId, ids.MountPublicId));
            await StageRootTransitionAsync(
                scope, database.MountId, false, root, TrashOperationType.Trash, operationId, now);
            AssertSuccess(await scope.TrashAudit.RecordRequestAsync(snapshot));
            AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());
            await transaction.RollbackAsync();
        }

        await using var verify = await database.OpenConnectionAsync();
        var rootAfter = await FolderRepositoryAssertions.ReadEntryAsync(verify, root.Id);
        var operationCount = await verify.ExecuteScalarAsync<int>("SELECT COUNT(*)::int FROM trash_operations");
        var auditCount = await verify.ExecuteScalarAsync<int>("SELECT COUNT(*)::int FROM audit_events");
        var outboxCount = await verify.ExecuteScalarAsync<int>("SELECT COUNT(*)::int FROM outbox_events");
        Assert.Multiple(() =>
        {
            Assert.That(rootAfter, Is.EqualTo(rootBefore));
            Assert.That(operationCount, Is.Zero);
            Assert.That(auditCount, Is.Zero);
            Assert.That(outboxCount, Is.Zero);
        });
    }

    [Test]
    [Explicit("Pending trash repository implementation.")]
    [Category("TrashRepositoryPendingContract")]
    [Property("CaseId", "RP-78-DB-04")]
    public async Task RecordRequestAsync_WithoutActiveTransaction_ShouldThrowWithoutAuditRow()
    {
        var folder = await database.InsertFolderAsync(database.MountId, null, "root");
        var operation = await data.InsertOperationAsync(
            TrashOperationType.Trash, folder, TrashOperationStatus.Pending);
        await using var scope = database.CreateScope();
        var snapshot = RequireSuccess(await scope.TrashReader.ReadAsync(operation.PublicId))!;
        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);

        Assert.ThrowsAsync<InvalidOperationException>(
            async () => await scope.TrashAudit.RecordRequestAsync(snapshot));

        await using var verify = await database.OpenConnectionAsync();
        var auditCount = await verify.ExecuteScalarAsync<int>("SELECT COUNT(*)::int FROM audit_events");
        Assert.That(auditCount, Is.Zero);
    }

    [Test]
    [Explicit("Pending trash repository implementation.")]
    [Category("TrashRepositoryPendingContract")]
    [Property("CaseId", "RP-78-DB-05")]
    public async Task RecordRequestAsync_WhenAuditInsertConstraintFailsOnSave_ShouldRollBackRequest()
    {
        var ids = await ReadIdentifiersAsync();
        var root = await SeedRequestRootAsync(TrashOperationType.Trash, folder: false);
        await using var sql = await database.OpenConnectionAsync();
        var rootBefore = await FolderRepositoryAssertions.ReadEntryAsync(sql, root.Id);
        await sql.ExecuteAsync(
            "ALTER TABLE audit_events ADD CONSTRAINT chk_test_reject_audit_insert CHECK (id < 0) NOT VALID");
        try
        {
            var now = UpdatedAt;
            await using (var scope = database.CreateScope())
            {
                await using var transaction = await scope.Context.Database.BeginTransactionAsync();
                var (snapshot, operationId) = await StageOperationAsync(
                    scope, TrashOperationType.Trash, database.MountId, root, TrashOperationTargetType.File,
                    UserId, now, new ContentLocation(ids.SpacePublicId, ids.MountPublicId));
                await StageRootTransitionAsync(
                    scope, database.MountId, false, root, TrashOperationType.Trash, operationId, now);
                AssertSuccess(await scope.TrashAudit.RecordRequestAsync(snapshot));

                var saved = await scope.UnitOfWork.SaveChangesAsync();

                Assert.That(saved.IsFailed, Is.True, "The audit row constraint must fail the save.");
                await transaction.RollbackAsync();
            }

            await using var verify = await database.OpenConnectionAsync();
            var rootAfter = await FolderRepositoryAssertions.ReadEntryAsync(verify, root.Id);
            var operationCount = await verify.ExecuteScalarAsync<int>("SELECT COUNT(*)::int FROM trash_operations");
            var auditCount = await verify.ExecuteScalarAsync<int>("SELECT COUNT(*)::int FROM audit_events");
            var outboxCount = await verify.ExecuteScalarAsync<int>("SELECT COUNT(*)::int FROM outbox_events");
            Assert.Multiple(() =>
            {
                Assert.That(rootAfter, Is.EqualTo(rootBefore));
                Assert.That(operationCount, Is.Zero);
                Assert.That(auditCount, Is.Zero);
                Assert.That(outboxCount, Is.Zero);
            });
        }
        finally
        {
            await sql.ExecuteAsync("ALTER TABLE audit_events DROP CONSTRAINT IF EXISTS chk_test_reject_audit_insert");
        }
    }

    [TestCase(FolderRepositoryTestDatabase.UserId)]
    [TestCase(null)]
    [Explicit("Pending trash repository implementation.")]
    [Category("TrashRepositoryPendingContract")]
    [Property("CaseId", "RP-79-DB-01")]
    public async Task RecordRestartAsync_ShouldAppendAdministratorAuditAfterConditionalRestart(
        long? originalRequesterUserId)
    {
        var ids = await ReadIdentifiersAsync();
        var (observed, seeded) = await SeedFailedOperationAsync(
            TrashOperationType.Trash, folder: true, originalRequesterUserId);
        var seededRow = await data.ReadOperationAsync(seeded.Id);
        var initialAudit = await SeedInitialRequestAuditAsync(seededRow);
        var now = UpdatedAt.AddMinutes(1);
        await using var scope = database.CreateScope();
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();
        var (change, _) = await RestartInTransactionAsync(scope, observed, now);

        AssertSuccess(await scope.TrashAudit.RecordRestartAsync(change, OtherUserId, RestartReason));
        AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());
        await transaction.CommitAsync();

        await using var verify = await database.OpenConnectionAsync();
        var auditRows = await TrashRepositoryTestData.ReadAuditRowsAsync(verify);
        Assert.That(auditRows, Has.Count.EqualTo(2));
        var preserved = await TrashRepositoryTestData.FindAuditAsync(verify, initialAudit.EventId);
        Assert.That(preserved, Is.EqualTo(initialAudit));
        var restartAudit = auditRows.Single(row => row.EventId != initialAudit.EventId);
        AssertNewSuccessfulAudit(restartAudit, "USER", OtherUserId, ids.OtherUserPublicId, SpaceId, ids.SpacePublicId);
        AssertAuditReferences(restartAudit, change, ids.SpacePublicId, ids.MountPublicId);
        AssertAuditReason(restartAudit, RestartReason);
        Assert.Multiple(() =>
        {
            Assert.That(restartAudit.EventId, Is.Not.EqualTo(initialAudit.EventId));
            Assert.That(restartAudit.EventType, Is.Not.EqualTo(initialAudit.EventType));
            Assert.That(string.IsNullOrWhiteSpace(restartAudit.EventType), Is.False);
        });
        var operation = await data.ReadOperationAsync(seeded.Id);
        var outboxCount = await verify.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)::int FROM outbox_events
            WHERE event_type = 'TrashOperationRequested' AND aggregate_public_id = @PublicId
            """, new { change.PublicId });
        Assert.Multiple(() =>
        {
            Assert.That(operation.Status, Is.EqualTo("PENDING"));
            Assert.That(operation.Attempt, Is.EqualTo(0));
            Assert.That(operation.CompletedAt, Is.Null);
            Assert.That(operation.UpdatedAt, Is.EqualTo(now));
            Assert.That(outboxCount, Is.EqualTo(1));
        });
    }

    [Test]
    [Explicit("Pending trash repository implementation.")]
    [Category("TrashRepositoryPendingContract")]
    [Property("CaseId", "RP-79-DB-02")]
    public async Task RecordRestartAsync_AfterRollbackThenRetry_ShouldAppendOnlyOneRestartAuditAndEvent()
    {
        var ids = await ReadIdentifiersAsync();
        var (observed, seeded) = await SeedFailedOperationAsync(
            TrashOperationType.Trash, folder: true, UserId);
        var rowBefore = await data.ReadOperationAsync(seeded.Id);
        var initialAudit = await SeedInitialRequestAuditAsync(rowBefore);
        var now = UpdatedAt.AddMinutes(1);
        await using (var firstScope = database.CreateScope())
        {
            await using var transaction = await firstScope.Context.Database.BeginTransactionAsync();
            var (change, _) = await RestartInTransactionAsync(firstScope, observed, now);
            AssertSuccess(await firstScope.TrashAudit.RecordRestartAsync(change, OtherUserId, RestartReason));
            AssertSuccess(await firstScope.UnitOfWork.SaveChangesAsync());
            await transaction.RollbackAsync();
        }

        await using var verify = await database.OpenConnectionAsync();
        var afterRollbackRow = await data.ReadOperationAsync(seeded.Id);
        var afterRollbackAudits = await TrashRepositoryTestData.ReadAuditRowsAsync(verify);
        var afterRollbackOutbox = await verify.ExecuteScalarAsync<int>("SELECT COUNT(*)::int FROM outbox_events");
        Assert.Multiple(() =>
        {
            Assert.That(afterRollbackRow, Is.EqualTo(rowBefore));
            Assert.That(afterRollbackAudits, Has.Count.EqualTo(1));
            Assert.That(afterRollbackAudits.Single(), Is.EqualTo(initialAudit));
            Assert.That(afterRollbackOutbox, Is.Zero);
        });

        await using (var secondScope = database.CreateScope())
        {
            await using var transaction = await secondScope.Context.Database.BeginTransactionAsync();
            var observedAgain = RequireSuccess(
                await secondScope.TrashReader.ReadAsync(seeded.PublicId))!;
            Assert.That(observedAgain, Is.EqualTo(observed));
            var (change, _) = await RestartInTransactionAsync(secondScope, observedAgain, now);
            AssertSuccess(await secondScope.TrashAudit.RecordRestartAsync(change, OtherUserId, RestartReason));
            AssertSuccess(await secondScope.UnitOfWork.SaveChangesAsync());
            await transaction.CommitAsync();
        }

        var afterCommitRow = await data.ReadOperationAsync(seeded.Id);
        var finalAudits = await TrashRepositoryTestData.ReadAuditRowsAsync(verify);
        var finalOutbox = await verify.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)::int FROM outbox_events
            WHERE event_type = 'TrashOperationRequested' AND aggregate_public_id = @PublicId
            """, new { PublicId = seeded.PublicId });
        Assert.Multiple(() =>
        {
            Assert.That(afterCommitRow.Status, Is.EqualTo("PENDING"));
            Assert.That(afterCommitRow.Attempt, Is.EqualTo(0));
            Assert.That(finalAudits, Has.Count.EqualTo(2));
            Assert.That(finalAudits.Single(row => row.EventId == initialAudit.EventId), Is.EqualTo(initialAudit));
            Assert.That(finalAudits.Count(row => row.EventId != initialAudit.EventId), Is.EqualTo(1));
            Assert.That(finalOutbox, Is.EqualTo(1));
        });
        var restartAudit = finalAudits.Single(row => row.EventId != initialAudit.EventId);
        AssertNewSuccessfulAudit(restartAudit, "USER", OtherUserId, ids.OtherUserPublicId, SpaceId, ids.SpacePublicId);
    }

    [Test]
    [Explicit("Pending trash repository implementation.")]
    [Category("TrashRepositoryPendingContract")]
    [Property("CaseId", "RP-79-DB-03")]
    public async Task RecordRestartAsync_WithoutActiveTransaction_ShouldThrowWithoutAuditRow()
    {
        var (observed, seeded) = await SeedFailedOperationAsync(
            TrashOperationType.Trash, folder: true, UserId);
        var initialAudit = await SeedInitialRequestAuditAsync(await data.ReadOperationAsync(seeded.Id));
        var domain = observed.ToDomain();
        AssertSuccess(domain.Restart(UpdatedAt.AddMinutes(1)));
        var change = TrashOperationSnapshot.FromDomain(domain);
        await using var scope = database.CreateScope();
        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);

        Assert.ThrowsAsync<InvalidOperationException>(
            async () => await scope.TrashAudit.RecordRestartAsync(change, OtherUserId, RestartReason));

        await using var verify = await database.OpenConnectionAsync();
        var auditRows = await TrashRepositoryTestData.ReadAuditRowsAsync(verify);
        Assert.Multiple(() =>
        {
            Assert.That(auditRows, Has.Count.EqualTo(1));
            Assert.That(auditRows.Single(), Is.EqualTo(initialAudit));
        });
    }

    [Test]
    [Explicit("Pending trash repository implementation.")]
    [Category("TrashRepositoryPendingContract")]
    [Property("CaseId", "RP-79-DB-04")]
    public async Task RecordRestartAsync_ShouldRecordOnlyRestartAuditForFailedRestoreOperation()
    {
        var ids = await ReadIdentifiersAsync();
        var folder = await database.InsertFolderAsync(database.MountId, null, "restore-target");
        var originalTrash = await data.InsertOperationAsync(
            TrashOperationType.Trash, folder, TrashOperationStatus.Completed);
        await data.SetStatesAsync(ContentLifecycleStatus.Restoring, originalTrash, [folder]);
        var restore = await data.InsertOperationAsync(
            TrashOperationType.Restore, folder, TrashOperationStatus.Failed,
            attempt: 2, lastErrorCode: CloudSharp.Core.Common.Errors.ErrorCodes.Trash.RetryExhausted);
        var now = UpdatedAt.AddMinutes(1);
        await using var scope = database.CreateScope();
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();
        var observed = RequireSuccess(await scope.TrashReader.ReadAsync(restore.PublicId))!;
        var (change, _) = await RestartInTransactionAsync(scope, observed, now);

        AssertSuccess(await scope.TrashAudit.RecordRestartAsync(change, OtherUserId, RestartReason));
        AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());
        await transaction.CommitAsync();

        await using var verify = await database.OpenConnectionAsync();
        var auditRows = await TrashRepositoryTestData.ReadAuditRowsAsync(verify);
        Assert.That(auditRows, Has.Count.EqualTo(1));
        var restartAudit = auditRows.Single();
        AssertNewSuccessfulAudit(restartAudit, "USER", OtherUserId, ids.OtherUserPublicId, SpaceId, ids.SpacePublicId);
        Assert.That(change.OperationType, Is.EqualTo(TrashOperationType.Restore));
        AssertAuditReferences(restartAudit, change, ids.SpacePublicId, ids.MountPublicId);
        AssertAuditReason(restartAudit, RestartReason);
        var operation = await data.ReadOperationAsync(restore.Id);
        var outboxCount = await verify.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)::int FROM outbox_events
            WHERE event_type = 'TrashOperationRequested' AND aggregate_public_id = @PublicId
            """, new { change.PublicId });
        Assert.Multiple(() =>
        {
            Assert.That(operation.Status, Is.EqualTo("PENDING"));
            Assert.That(operation.Attempt, Is.EqualTo(0));
            Assert.That(outboxCount, Is.EqualTo(1));
        });
    }

    private async Task<TestIdentifiers> ReadIdentifiersAsync()
    {
        await using var sql = await database.OpenConnectionAsync();
        return await sql.QuerySingleAsync<TestIdentifiers>("""
            SELECT s.public_id AS "SpacePublicId", m.public_id AS "MountPublicId",
                   owner.public_id AS "OwnerUserPublicId", other.public_id AS "OtherUserPublicId"
            FROM mounts AS m
            JOIN spaces AS s ON s.id = m.space_id
            JOIN users AS owner ON owner.id = @UserId
            JOIN users AS other ON other.id = @OtherUserId
            WHERE m.id = @MountId
            """, new { database.MountId, UserId, OtherUserId });
    }

    private async Task<SeededEntry> SeedRequestRootAsync(TrashOperationType type, bool folder)
    {
        var status = type == TrashOperationType.Trash
            ? ContentLifecycleStatus.Active
            : ContentLifecycleStatus.Trashed;
        return folder
            ? await database.InsertFolderAsync(database.MountId, null, "root", status: status)
            : await database.InsertFileAsync(database.MountId, null, "root.txt", status: status);
    }

    private static TrashOperationTargetType ToTargetType(bool folder) =>
        folder ? TrashOperationTargetType.Folder : TrashOperationTargetType.File;

    private static async Task<(TrashOperationSnapshot Snapshot, long OperationId)> StageOperationAsync(
        FolderRepositoryScope scope,
        TrashOperationType type,
        long mountId,
        SeededEntry target,
        TrashOperationTargetType targetType,
        long? requestedByUserId,
        DateTimeOffset now,
        ContentLocation location)
    {
        var domain = RequireSuccess(TrashOperation.Create(
            SpaceId,
            mountId,
            requestedByUserId,
            type,
            new TrashOperationTarget(target.Id, targetType, target.PublicId!.Value),
            now,
            location));
        var operationId = RequireSuccess(await scope.Trash.AddAsync(domain));
        return (TrashOperationSnapshot.FromDomain(domain) with { Id = operationId }, operationId);
    }

    private async Task StageRootTransitionAsync(
        FolderRepositoryScope scope,
        long mountId,
        bool folder,
        SeededEntry root,
        TrashOperationType type,
        long operationId,
        DateTimeOffset now)
    {
        if (folder)
        {
            var read = RequireSuccess(await scope.Folders.ReadAsync(mountId, root.PublicId!.Value))!;
            var expectedVersion = read.Folder.Version;
            var transition = type == TrashOperationType.Trash
                ? read.Folder.BeginTrash(operationId, now)
                : read.Folder.BeginPurge(operationId, now);
            AssertSuccess(transition);
            AssertSuccess(await scope.Writer.UpdateAsync(read.Folder, expectedVersion));
            return;
        }

        var fileRead = RequireSuccess(await scope.FileReader.ReadAsync(mountId, root.PublicId!.Value))!;
        var fileExpectedVersion = fileRead.File.Version;
        var fileTransition = type == TrashOperationType.Trash
            ? fileRead.File.BeginTrash(operationId, now)
            : fileRead.File.BeginPurge(operationId, now);
        AssertSuccess(fileTransition);
        AssertSuccess(await scope.FileWriter.UpdateAsync(fileRead.File, fileExpectedVersion));
    }

    private async Task<(TrashOperationSnapshot Observed, SeededOperation Seeded)> SeedFailedOperationAsync(
        TrashOperationType type,
        bool folder,
        long? requestedByUserId)
    {
        SeededEntry target = folder
            ? await database.InsertFolderAsync(database.MountId, null, "restart-target")
            : await database.InsertFileAsync(database.MountId, null, "restart-target.txt");
        var seeded = await data.InsertOperationAsync(
            type, target, TrashOperationStatus.Failed, requestedByUserId,
            attempt: 2, lastErrorCode: CloudSharp.Core.Common.Errors.ErrorCodes.Trash.RetryExhausted);
        await using var scope = database.CreateScope();
        var observed = RequireSuccess(await scope.TrashReader.ReadAsync(seeded.PublicId))!;
        return (observed, seeded);
    }

    private async Task<(TrashOperationSnapshot Change, long OperationId)> RestartInTransactionAsync(
        FolderRepositoryScope scope,
        TrashOperationSnapshot observed,
        DateTimeOffset now)
    {
        var domain = observed.ToDomain();
        AssertSuccess(domain.Restart(now));
        var change = TrashOperationSnapshot.FromDomain(domain);
        var applied = RequireSuccess(await scope.Trash.TryUpdateAsync(domain, observed));
        Assert.That(applied, Is.True, "The restart conditional update must succeed.");
        return (change, change.Id);
    }

    private async Task<AuditEventRow> SeedInitialRequestAuditAsync(TrashOperationRow row)
    {
        var eventId = Guid.CreateVersion7();
        await data.InsertAuditAsync(
            eventId,
            "SeededRequestAudit",
            row.RequestedByUserId is null ? "SYSTEM" : "USER",
            row.RequestedByUserId,
            row.RequesterPublicId,
            "TrashOperation",
            row.PublicId,
            row.SpaceId,
            row.SpacePublicId,
            metadataJson: "{}",
            occurredAt: row.CreatedAt);
        await using var sql = await database.OpenConnectionAsync();
        return (await TrashRepositoryTestData.FindAuditAsync(sql, eventId))!;
    }

    private static async Task<long> CountAsync(FolderRepositoryScope scope, string table) =>
        (await scope.QuerySqlAsync<long>($"SELECT COUNT(*)::bigint AS \"Value\" FROM {table}")).Single();

    private static void AssertNewSuccessfulAudit(
        AuditEventRow row,
        string actorType,
        long? actorUserId,
        Guid? actorPublicId,
        long expectedSpaceId,
        Guid expectedSpacePublicId)
    {
        Assert.Multiple(() =>
        {
            Assert.That(row.SourceEventId, Is.Null);
            Assert.That(row.Outcome, Is.EqualTo("SUCCESS"));
            Assert.That(string.IsNullOrWhiteSpace(row.EventType), Is.False);
            Assert.That(row.EventId, Is.Not.EqualTo(Guid.Empty));
            Assert.That(row.EventId.Version, Is.EqualTo(7));
            Assert.That(row.ActorType, Is.EqualTo(actorType));
            Assert.That(row.ActorUserId, Is.EqualTo(actorUserId));
            Assert.That(row.ActorPublicId, Is.EqualTo(actorPublicId));
            Assert.That(row.SpaceId, Is.EqualTo(expectedSpaceId));
            Assert.That(row.SpacePublicId, Is.EqualTo(expectedSpacePublicId));
            Assert.That(row.OccurredAt.Offset, Is.EqualTo(TimeSpan.Zero));
            Assert.That(row.OccurredAt, Is.GreaterThan(DateTimeOffset.UnixEpoch));
        });
        AssertAuditMetadataSafe(row.MetadataJson);
    }

    private static void AssertAuditReferences(
        AuditEventRow row,
        TrashOperationSnapshot snapshot,
        Guid spacePublicId,
        Guid mountPublicId)
    {
        Assert.Multiple(() =>
        {
            Assert.That(row.SpaceId, Is.EqualTo(snapshot.SpaceId));
            Assert.That(row.SpacePublicId, Is.EqualTo(spacePublicId));
            Assert.That(ContainsIdentifier(row, snapshot.PublicId), Is.True,
                $"Audit row must preserve operation public id: {row.MetadataJson}");
            Assert.That(ContainsIdentifier(row, snapshot.Target.PublicId), Is.True,
                $"Audit row must preserve target public id: {row.MetadataJson}");
            Assert.That(ContainsIdentifier(row, mountPublicId), Is.True,
                $"Audit row must preserve mount public id: {row.MetadataJson}");
            Assert.That(ContainsTypeValue(row, snapshot.OperationType), Is.True,
                $"Audit row must preserve operation type: {row.SubjectType} / {row.MetadataJson}");
            Assert.That(ContainsTypeValue(row, snapshot.Target.Type), Is.True,
                $"Audit row must preserve target type: {row.SubjectType} / {row.MetadataJson}");
        });
    }

    private static bool ContainsIdentifier(AuditEventRow row, Guid value)
    {
        if (row.SubjectPublicId == value)
        {
            return true;
        }

        var text = value.ToString("D");
        return row.MetadataJson.Contains(text, StringComparison.OrdinalIgnoreCase)
            || (row.SubjectType?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private static bool ContainsTypeValue(AuditEventRow row, Enum value)
    {
        var labels = new[] { value.ToString(), TrashRepositoryTestData.Label(value) };
        var texts = JsonStringValues(row.MetadataJson).ToList();
        if (row.SubjectType is not null)
        {
            texts.Add(row.SubjectType);
        }

        return texts.Any(text => labels.Any(label =>
            string.Equals(text, label, StringComparison.OrdinalIgnoreCase)));
    }

    private static void AssertAuditReason(AuditEventRow row, string reason)
    {
        var present = row.ReasonCode == reason
            || row.MetadataJson.Contains(reason, StringComparison.Ordinal)
            || JsonStringValues(row.MetadataJson).Any(value =>
                value.Contains(reason, StringComparison.Ordinal));
        Assert.That(present, Is.True, $"Audit row must preserve the restart reason: {row.MetadataJson}");
    }

    private static void AssertAuditMetadataSafe(string metadataJson)
    {
        using var document = JsonDocument.Parse(metadataJson);
        Assert.That(document.RootElement.ValueKind, Is.EqualTo(JsonValueKind.Object));
        AssertNoSensitiveKeys(document.RootElement);
    }

    private static void AssertNoSensitiveKeys(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                Assert.That(ForbiddenMetadataKeys.Contains(property.Name), Is.False,
                    $"Audit metadata must not contain sensitive key '{property.Name}'.");
                AssertNoSensitiveKeys(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                AssertNoSensitiveKeys(item);
            }
        }
    }

    private static IReadOnlyList<string> JsonStringValues(string metadataJson)
    {
        using var document = JsonDocument.Parse(metadataJson);
        var values = new List<string>();
        CollectStrings(document.RootElement, values);
        return values;
    }

    private static void CollectStrings(JsonElement element, List<string> values)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                values.Add(element.GetString()!);
                break;
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    CollectStrings(property.Value, values);
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    CollectStrings(item, values);
                }
                break;
        }
    }

    private sealed record TestIdentifiers(
        Guid SpacePublicId,
        Guid MountPublicId,
        Guid OwnerUserPublicId,
        Guid OtherUserPublicId);
}
