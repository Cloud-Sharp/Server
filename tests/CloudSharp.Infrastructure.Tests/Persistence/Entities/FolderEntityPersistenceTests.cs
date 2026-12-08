using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Folders;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NUnit.Framework;
using Testcontainers.PostgreSql;
using ContentFile = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Infrastructure.Tests.Persistence.Entities;

[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class FolderEntityPersistenceTests
{
    private const long SpaceId = 1;
    private const long MountId = 1;
    private const long OtherMountId = 2;
    private const long UserId = 1;
    private static readonly DateTimeOffset CreatedAt = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private PostgreSqlContainer? postgres;
    private ServiceProvider? services;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        postgres = new PostgreSqlBuilder()
            .WithImage("postgres:17-alpine")
            .WithDatabase("cloudsharp_folder_mapping_tests")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();
        await postgres.StartAsync();

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:PostgreSql"] = postgres.GetConnectionString(),
            })
            .Build();
        services = new ServiceCollection()
            .AddPostgreSqlPersistence(configuration)
            .BuildServiceProvider();

        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();
        await using var connection = new NpgsqlConnection(postgres.GetConnectionString());
        await connection.ExecuteAsync("""
            INSERT INTO users (id, public_id, email, normalized_email, password_hash, created_at, updated_at)
            VALUES (@UserId, @UserPublicId, 'folder-test@example.com', 'FOLDER-TEST@EXAMPLE.COM', 'test-hash', @CreatedAt, @CreatedAt);

            INSERT INTO spaces (id, public_id, owner_user_id, name, created_at, updated_at)
            VALUES (@SpaceId, @SpacePublicId, @UserId, 'Folder test space', @CreatedAt, @CreatedAt);

            INSERT INTO mounts (id, public_id, space_id, name, visibility, created_at, updated_at)
            VALUES (@MountId, @MountPublicId, @SpaceId, 'Folder test mount', 'PRIVATE', @CreatedAt, @CreatedAt),
                   (@OtherMountId, @OtherMountPublicId, @SpaceId, 'Other mount', 'PRIVATE', @CreatedAt, @CreatedAt);
            """, new
        {
            UserId,
            SpaceId,
            MountId,
            OtherMountId,
            UserPublicId = Guid.CreateVersion7(),
            SpacePublicId = Guid.CreateVersion7(),
            MountPublicId = Guid.CreateVersion7(),
            OtherMountPublicId = Guid.CreateVersion7(),
            CreatedAt,
        });
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        if (services is not null)
        {
            await services.DisposeAsync();
        }

        if (postgres is not null)
        {
            await postgres.DisposeAsync();
        }
    }

    [Test]
    public async Task SaveChangesAsync_ShouldRoundTripFolderWithSharedGeneratedId()
    {
        var parent = await PersistFolderAsync(Folder.Create(SpaceId, MountId, null, UserId, "Parent", CreatedAt).Value);
        var child = Folder.Create(SpaceId, MountId, parent.Id, UserId, "Child", CreatedAt).Value;
        var persisted = await PersistFolderAsync(child);

        await using var scope = services!.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var loaded = await context.Folders.AsNoTracking().Include(folder => folder.Entry)
            .SingleAsync(folder => folder.Entry.PublicId == child.PublicId);
        var restored = loaded.ToDomain();

        Assert.Multiple(() =>
        {
            Assert.That(child.Id, Is.Zero);
            Assert.That(persisted.Id, Is.Positive);
            Assert.That(persisted.Entry.Id, Is.EqualTo(persisted.Id));
            Assert.That(loaded.Entry.Id, Is.EqualTo(loaded.Id));
            Assert.That(loaded.Entry.MountId, Is.EqualTo(loaded.MountId));
            Assert.That(restored.Id, Is.EqualTo(persisted.Id));
            Assert.That(restored.ParentFolderId, Is.EqualTo(parent.Id));
            Assert.That(restored.PublicId, Is.EqualTo(child.PublicId));
            Assert.That(restored.Name, Is.EqualTo(child.Name));
            Assert.That(restored.Version, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task SaveChangesAsync_ShouldRoundTripFileUnderFolderWithSharedGeneratedId()
    {
        var parent = await PersistFolderAsync(Folder.Create(SpaceId, MountId, null, UserId, "File parent", CreatedAt).Value);
        var file = ContentFile.Create(
            SpaceId, MountId, parent.Id, UserId, "Report.pdf", "local", "test-object", 42,
            malwareScanEnabled: false, now: CreatedAt, mimeType: "application/pdf", sha256Checksum: new string('a', 64)).Value;

        await using var scope = services!.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var entity = FileEntity.FromDomain(file);
        context.Files.Add(entity);
        await context.SaveChangesAsync();

        var loaded = await context.Files.AsNoTracking().Include(row => row.Entry)
            .SingleAsync(row => row.Entry.PublicId == file.PublicId);
        var restored = loaded.ToDomain();

        Assert.Multiple(() =>
        {
            Assert.That(file.Id, Is.Zero);
            Assert.That(entity.Id, Is.Positive);
            Assert.That(entity.Entry.Id, Is.EqualTo(entity.Id));
            Assert.That(loaded.Id, Is.EqualTo(entity.Id));
            Assert.That(loaded.Entry.MountId, Is.EqualTo(loaded.MountId));
            Assert.That(restored.ParentFolderId, Is.EqualTo(parent.Id));
            Assert.That(restored.ScanStatus, Is.EqualTo(FileScanStatus.Skipped));
            Assert.That(restored.Sha256Checksum, Is.EqualTo(file.Sha256Checksum));
        });
    }

    [Test]
    public async Task SaveChangesAsync_WithRestoringFileAtMountRoot_ShouldRejectDuplicateFolderName()
    {
        await using var connection = new NpgsqlConnection(postgres!.GetConnectionString());
        await connection.ExecuteAsync("""
            INSERT INTO directory_entries
                (public_id, space_id, mount_id, entry_type, name, normalized_name, lifecycle_status,
                 created_by_user_id, created_at, updated_at, trashed_at)
            VALUES (@PublicId, @SpaceId, @MountId, 'FILE', 'Mixed name', 'MIXED NAME', 'RESTORING',
                    @UserId, @CreatedAt, @CreatedAt, @CreatedAt)
            """, new { PublicId = Guid.CreateVersion7(), SpaceId, MountId, UserId, CreatedAt });

        var folder = Folder.Create(SpaceId, MountId, null, UserId, "mixed name", CreatedAt).Value;
        var failure = Assert.ThrowsAsync<DbUpdateException>(() => PersistFolderAsync(folder));
        Assert.That(failure!.InnerException, Is.TypeOf<PostgresException>());
        var postgresError = (PostgresException)failure.InnerException!;

        Assert.Multiple(() =>
        {
            Assert.That(postgresError.SqlState, Is.EqualTo(PostgresErrorCodes.UniqueViolation));
            Assert.That(postgresError.ConstraintName, Is.EqualTo("ux_entries_parent_name_live"));
        });
        var folderExists = await connection.QuerySingleAsync<bool>(
            "SELECT EXISTS (SELECT 1 FROM directory_entries WHERE public_id = @PublicId)", new { folder.PublicId });
        Assert.That(folderExists, Is.False);
    }

    [Test]
    public async Task SaveChangesAsync_WithParentFromAnotherMount_ShouldRejectFolder()
    {
        var parent = await PersistFolderAsync(Folder.Create(SpaceId, OtherMountId, null, UserId, "Foreign parent", CreatedAt).Value);
        var folder = Folder.Create(SpaceId, MountId, parent.Id, UserId, "Cross-mount child", CreatedAt).Value;

        var failure = Assert.ThrowsAsync<DbUpdateException>(() => PersistFolderAsync(folder));
        Assert.That(failure!.InnerException, Is.TypeOf<PostgresException>());
        var postgresError = (PostgresException)failure.InnerException!;

        Assert.Multiple(() =>
        {
            Assert.That(postgresError.SqlState, Is.EqualTo(PostgresErrorCodes.ForeignKeyViolation));
            Assert.That(postgresError.ConstraintName, Is.EqualTo("fk_entries_parent_folder"));
        });
        await using var connection = new NpgsqlConnection(postgres!.GetConnectionString());
        var folderExists = await connection.QuerySingleAsync<bool>(
            "SELECT EXISTS (SELECT 1 FROM directory_entries WHERE public_id = @PublicId)", new { folder.PublicId });
        Assert.That(folderExists, Is.False);
    }

    [Test]
    public async Task SaveChangesAsync_WithStaleDirectoryEntryVersion_ShouldRejectFolderUpdate()
    {
        var folder = Folder.Create(SpaceId, MountId, null, UserId, "Original", CreatedAt).Value;
        var persisted = await PersistFolderAsync(folder);
        await using var scope = services!.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tracked = await context.Folders.Include(row => row.Entry).SingleAsync(row => row.Id == persisted.Id);
        var snapshot = tracked.ToDomain();

        await using var connection = new NpgsqlConnection(postgres!.GetConnectionString());
        await connection.ExecuteAsync("UPDATE directory_entries SET version = version + 1 WHERE id = @Id", new { persisted.Id });
        Assert.That(snapshot.Rename("Stale rename", CreatedAt.AddHours(1)).IsSuccess, Is.True);
        tracked.UpdateFrom(snapshot);

        Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => context.SaveChangesAsync());
        var storedName = await connection.QuerySingleAsync<string>(
            "SELECT name FROM directory_entries WHERE id = @Id", new { persisted.Id });
        Assert.That(storedName, Is.EqualTo(folder.Name));
    }

    private async Task<FolderEntity> PersistFolderAsync(Folder folder)
    {
        await using var scope = services!.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var entity = FolderEntity.FromDomain(folder);
        context.Folders.Add(entity);
        await context.SaveChangesAsync();
        return entity;
    }
}
