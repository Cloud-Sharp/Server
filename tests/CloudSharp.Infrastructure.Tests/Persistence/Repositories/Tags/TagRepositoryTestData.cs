using CloudSharp.Core.Domain.Tags;
using CloudSharp.Infrastructure.Persistence.Entities;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Tags;

internal sealed record SeededTag(
    long Id,
    Guid PublicId,
    long SpaceId,
    string Name,
    string NormalizedName,
    string Color,
    TagStatus Status,
    long? CreatedByUserId,
    string? AutoTagKey,
    long Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DeletedAt)
{
    /// <summary>저장된 값 그대로의 독립 도메인 snapshot이다. 추적 여부와 무관한 Update 시험에 쓴다.</summary>
    public Tag ToDomain() => Tag.Reconstitute(
        Id,
        PublicId,
        SpaceId,
        CreatedByUserId,
        AutoTagKey,
        Name,
        NormalizedName,
        Color,
        Status,
        Version,
        CreatedAt,
        UpdatedAt,
        DeletedAt);
}

internal sealed record SeededFileTag(
    long Id,
    long SpaceId,
    long MountId,
    long FileId,
    long TagId,
    long? CreatedByUserId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DeletedAt)
{
    public FileTag ToDomain() => FileTag.Reconstitute(
        Id,
        SpaceId,
        MountId,
        FileId,
        TagId,
        CreatedByUserId,
        CreatedAt,
        DeletedAt);
}

internal sealed record TagRow(
    long Id,
    Guid PublicId,
    long SpaceId,
    string Name,
    string NormalizedName,
    string Color,
    string Status,
    long? CreatedByUserId,
    string? AutoTagKey,
    long Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DeletedAt);

internal sealed record FileTagRow(
    long Id,
    long SpaceId,
    long MountId,
    long FileId,
    long TagId,
    long? CreatedByUserId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DeletedAt);

internal sealed record FileVersionRow(
    long Id,
    string Name,
    string NormalizedName,
    long Version,
    DateTimeOffset UpdatedAt);

/// <summary>
/// Tag 저장소 계약 테스트가 쓰는 PostgreSQL 데이터다. 시각은 UTC 마이크로초 정밀도로 넣고,
/// 순서와 값을 통제하기 위해 내부 ID를 지정할 수 있다. 지정한 ID 뒤에는 identity 시퀀스를 맞춘다.
/// </summary>
internal sealed class TagRepositoryTestData(FolderRepositoryTestDatabase database)
{
    public const string DefaultColor = "#123ABC";
    public const string ImageKey = "magika:image";
    public const string CodeKey = "magika:code";

    public async Task<SeededTag> InsertTagAsync(
        long spaceId,
        string name,
        string? normalizedName = null,
        string color = DefaultColor,
        TagStatus status = TagStatus.Active,
        long? createdByUserId = FolderRepositoryTestDatabase.UserId,
        string? autoTagKey = null,
        long version = 1,
        DateTimeOffset? createdAt = null,
        DateTimeOffset? updatedAt = null,
        DateTimeOffset? deletedAt = null,
        long? id = null,
        Guid? publicId = null)
    {
        await using var sql = await database.OpenConnectionAsync();
        return await InsertTagOnConnectionAsync(
            sql,
            spaceId,
            name,
            normalizedName,
            color,
            status,
            createdByUserId,
            autoTagKey,
            version,
            createdAt,
            updatedAt,
            deletedAt,
            id,
            publicId);
    }

    public async Task<IReadOnlyList<SeededTag>> InsertActiveTagsAsync(
        long spaceId,
        int count,
        DateTimeOffset start,
        TimeSpan? step = null)
    {
        var increment = step ?? TimeSpan.FromMinutes(1);
        await using var sql = await database.OpenConnectionAsync();
        var tags = new List<SeededTag>(count);
        for (var index = 0; index < count; index++)
        {
            tags.Add(await InsertTagOnConnectionAsync(
                sql,
                spaceId,
                $"Tag {index:D3}",
                createdAt: start.Add(increment * index)));
        }

        return tags;
    }

    public async Task<SeededFileTag> InsertFileTagAsync(
        long spaceId,
        long mountId,
        long fileId,
        long tagId,
        long? createdByUserId = FolderRepositoryTestDatabase.UserId,
        DateTimeOffset? createdAt = null,
        DateTimeOffset? deletedAt = null,
        long? id = null)
    {
        var created = createdAt ?? FolderRepositoryTestDatabase.CreatedAt;
        await using var sql = await database.OpenConnectionAsync();
        var insertedId = await sql.QuerySingleAsync<long>("""
            INSERT INTO file_tags
                (id, space_id, mount_id, file_id, tag_id, created_by_user_id, created_at, deleted_at)
            VALUES
                (COALESCE(@Id::bigint, nextval(pg_get_serial_sequence('file_tags', 'id'))),
                 @SpaceId, @MountId, @FileId, @TagId, @CreatedByUserId, @CreatedAt, @DeletedAt)
            RETURNING id;
            """, new
        {
            Id = id,
            SpaceId = spaceId,
            MountId = mountId,
            FileId = fileId,
            TagId = tagId,
            CreatedByUserId = createdByUserId,
            CreatedAt = created,
            DeletedAt = deletedAt,
        });
        if (id is not null)
        {
            await sql.ExecuteAsync(
                "SELECT setval(pg_get_serial_sequence('file_tags', 'id'), (SELECT MAX(id) FROM file_tags))");
        }

        return new SeededFileTag(
            insertedId, spaceId, mountId, fileId, tagId, createdByUserId, created, deletedAt);
    }

    public async Task<TagRow> ReadTagAsync(NpgsqlConnection sql, long id)
    {
        object row = await sql.QuerySingleAsync($"{TagSelect} WHERE id = @Id", new { Id = id });
        return ToTagRow(row);
    }

    public async Task<TagRow?> FindTagAsync(NpgsqlConnection sql, Guid publicId)
    {
        object? row = await sql.QuerySingleOrDefaultAsync(
            $"{TagSelect} WHERE public_id = @PublicId", new { PublicId = publicId });
        return row is null ? null : ToTagRow(row);
    }

    public async Task<IReadOnlyList<TagRow>> ReadTagsAsync(NpgsqlConnection sql, long? spaceId = null)
    {
        var rows = await sql.QueryAsync(
            spaceId is null
                ? $"{TagSelect} ORDER BY id"
                : $"{TagSelect} WHERE space_id = @SpaceId ORDER BY id",
            new { SpaceId = spaceId });
        var result = new List<TagRow>();
        foreach (object row in rows)
        {
            result.Add(ToTagRow(row));
        }

        return result;
    }

    public async Task<FileTagRow> ReadFileTagAsync(NpgsqlConnection sql, long id)
    {
        object row = await sql.QuerySingleAsync($"{FileTagSelect} WHERE id = @Id", new { Id = id });
        return ToFileTagRow(row);
    }

    public async Task<IReadOnlyList<FileTagRow>> ReadFileTagsAsync(NpgsqlConnection sql, long? fileId = null)
    {
        var rows = await sql.QueryAsync(
            fileId is null
                ? $"{FileTagSelect} ORDER BY id"
                : $"{FileTagSelect} WHERE file_id = @FileId ORDER BY id",
            new { FileId = fileId });
        var result = new List<FileTagRow>();
        foreach (object row in rows)
        {
            result.Add(ToFileTagRow(row));
        }

        return result;
    }

    public async Task<FileVersionRow> ReadFileVersionAsync(NpgsqlConnection sql, long fileId)
    {
        object row = await sql.QuerySingleAsync(FileVersionSelect + " WHERE id = @FileId", new { FileId = fileId });
        return ToFileVersionRow(row);
    }

    /// <summary>scope의 현재 트랜잭션으로 tags 행을 읽는다. 저장 전후 등록 상태를 확인할 때 쓴다.</summary>
    public async Task<TagRow?> FindTagInScopeAsync(
        FolderRepositoryScope scope,
        Guid publicId,
        CancellationToken cancellationToken = default)
    {
        var rows = await QueryDynamicInScopeAsync(
            scope,
            $"{TagSelect} WHERE public_id = @PublicId",
            new { PublicId = publicId },
            cancellationToken);
        return rows.Count == 0 ? null : ToTagRow(rows[0]);
    }

    public async Task<TagRow> ReadTagInScopeAsync(
        FolderRepositoryScope scope,
        long id,
        CancellationToken cancellationToken = default)
    {
        var rows = await QueryDynamicInScopeAsync(
            scope,
            $"{TagSelect} WHERE id = @Id",
            new { Id = id },
            cancellationToken);
        return ToTagRow(rows.Single());
    }

    public async Task<IReadOnlyList<FileTagRow>> ReadFileTagsInScopeAsync(
        FolderRepositoryScope scope,
        long fileId,
        CancellationToken cancellationToken = default)
    {
        var rows = await QueryDynamicInScopeAsync(
            scope,
            $"{FileTagSelect} WHERE file_id = @FileId ORDER BY id",
            new { FileId = fileId },
            cancellationToken);
        var result = new List<FileTagRow>(rows.Count);
        foreach (var row in rows)
        {
            result.Add(ToFileTagRow(row));
        }

        return result;
    }

    public async Task<FileVersionRow> ReadFileVersionInScopeAsync(
        FolderRepositoryScope scope,
        long fileId,
        CancellationToken cancellationToken = default)
    {
        var rows = await QueryDynamicInScopeAsync(
            scope,
            FileVersionSelect + " WHERE id = @FileId",
            new { FileId = fileId },
            cancellationToken);
        return ToFileVersionRow(rows.Single());
    }

    public Task<int> UpdateTagInScopeAsync(
        FolderRepositoryScope scope,
        Tag tag,
        long expectedVersion) =>
        scope.ExecuteSqlAsync("""
            UPDATE tags
            SET name = @Name, normalized_name = @NormalizedName, color = @Color,
                status = @Status::tag_status_t, auto_tag_key = @AutoTagKey,
                version = @Version, updated_at = @UpdatedAt, deleted_at = @DeletedAt
            WHERE id = @Id AND version = @ExpectedVersion
            """, new
        {
            tag.Id,
            tag.Name,
            tag.NormalizedName,
            tag.Color,
            Status = FolderRepositoryTestDatabase.ToLabel(tag.Status),
            tag.AutoTagKey,
            tag.Version,
            tag.UpdatedAt,
            tag.DeletedAt,
            ExpectedVersion = expectedVersion,
        });

    private static async Task<List<object>> QueryDynamicInScopeAsync(
        FolderRepositoryScope scope,
        string sql,
        object? parameters,
        CancellationToken cancellationToken)
    {
        var command = scope.Session.CreateCommand(sql, parameters, cancellationToken: cancellationToken);
        var rows = await scope.Session.Connection.QueryAsync(command);
        var result = new List<object>();
        foreach (object row in rows)
        {
            result.Add(row);
        }

        return result;
    }

    private static TagRow ToTagRow(object row)
    {
        dynamic values = row;
        return new TagRow(
            (long)values.Id,
            (Guid)values.PublicId,
            (long)values.SpaceId,
            (string)values.Name,
            (string)values.NormalizedName,
            (string)values.Color,
            (string)values.Status,
            (long?)values.CreatedByUserId,
            (string?)values.AutoTagKey,
            (long)values.Version,
            (DateTimeOffset)values.CreatedAt,
            (DateTimeOffset)values.UpdatedAt,
            (DateTimeOffset?)values.DeletedAt);
    }

    private static FileTagRow ToFileTagRow(object row)
    {
        dynamic values = row;
        return new FileTagRow(
            (long)values.Id,
            (long)values.SpaceId,
            (long)values.MountId,
            (long)values.FileId,
            (long)values.TagId,
            (long?)values.CreatedByUserId,
            (DateTimeOffset)values.CreatedAt,
            (DateTimeOffset?)values.DeletedAt);
    }

    private static FileVersionRow ToFileVersionRow(object row)
    {
        dynamic values = row;
        return new FileVersionRow(
            (long)values.Id,
            (string)values.Name,
            (string)values.NormalizedName,
            (long)values.Version,
            (DateTimeOffset)values.UpdatedAt);
    }

    private const string FileVersionSelect = """
        SELECT id AS "Id", name AS "Name", normalized_name AS "NormalizedName",
               version AS "Version", updated_at AS "UpdatedAt"
        FROM directory_entries
        """;

    /// <summary>scope의 EF ChangeTracker가 같은 ID의 TagEntity를 추적하게 한다.</summary>
    public async Task<TagEntity> LoadTrackedTagAsync(FolderRepositoryScope scope, long tagId) =>
        await scope.Context.Tags.SingleAsync(tag => tag.Id == tagId);

    /// <summary>scope의 EF ChangeTracker가 같은 ID의 FileTagEntity를 추적하게 한다.</summary>
    public async Task<FileTagEntity> LoadTrackedFileTagAsync(FolderRepositoryScope scope, long fileTagId) =>
        await scope.Context.FileTags.SingleAsync(link => link.Id == fileTagId);

    public static void AssertTagMatchesRow(Tag tag, TagRow row) => Assert.Multiple(() =>
    {
        Assert.That(tag.Id, Is.EqualTo(row.Id));
        Assert.That(tag.PublicId, Is.EqualTo(row.PublicId));
        Assert.That(tag.SpaceId, Is.EqualTo(row.SpaceId));
        Assert.That(tag.CreatedByUserId, Is.EqualTo(row.CreatedByUserId));
        Assert.That(tag.AutoTagKey, Is.EqualTo(row.AutoTagKey));
        Assert.That(tag.Name, Is.EqualTo(row.Name));
        Assert.That(tag.NormalizedName, Is.EqualTo(row.NormalizedName));
        Assert.That(tag.Color, Is.EqualTo(row.Color));
        Assert.That(FolderRepositoryTestDatabase.ToLabel(tag.Status), Is.EqualTo(row.Status));
        Assert.That(tag.Version, Is.EqualTo(row.Version));
        Assert.That(tag.CreatedAt, Is.EqualTo(row.CreatedAt));
        Assert.That(tag.UpdatedAt, Is.EqualTo(row.UpdatedAt));
        Assert.That(tag.DeletedAt, Is.EqualTo(row.DeletedAt));
    });

    public static void AssertFileTagMatchesRow(FileTag link, FileTagRow row) => Assert.Multiple(() =>
    {
        Assert.That(link.Id, Is.EqualTo(row.Id));
        Assert.That(link.SpaceId, Is.EqualTo(row.SpaceId));
        Assert.That(link.MountId, Is.EqualTo(row.MountId));
        Assert.That(link.FileId, Is.EqualTo(row.FileId));
        Assert.That(link.TagId, Is.EqualTo(row.TagId));
        Assert.That(link.CreatedByUserId, Is.EqualTo(row.CreatedByUserId));
        Assert.That(link.CreatedAt, Is.EqualTo(row.CreatedAt));
        Assert.That(link.DeletedAt, Is.EqualTo(row.DeletedAt));
    });

    private async Task<SeededTag> InsertTagOnConnectionAsync(
        NpgsqlConnection sql,
        long spaceId,
        string name,
        string? normalizedName = null,
        string color = DefaultColor,
        TagStatus status = TagStatus.Active,
        long? createdByUserId = FolderRepositoryTestDatabase.UserId,
        string? autoTagKey = null,
        long version = 1,
        DateTimeOffset? createdAt = null,
        DateTimeOffset? updatedAt = null,
        DateTimeOffset? deletedAt = null,
        long? id = null,
        Guid? publicId = null)
    {
        var created = createdAt ?? FolderRepositoryTestDatabase.CreatedAt;
        var updated = updatedAt ?? (status == TagStatus.Deleted ? created.AddMinutes(1) : created);
        DateTimeOffset? deleted = status == TagStatus.Deleted ? deletedAt ?? updated : null;
        var tagPublicId = publicId ?? Guid.CreateVersion7();
        var storedNormalizedName = normalizedName ?? name.ToUpperInvariant();
        var insertedId = await sql.QuerySingleAsync<long>("""
            INSERT INTO tags
                (id, public_id, space_id, name, normalized_name, color, status, created_by_user_id,
                 auto_tag_key, version, created_at, updated_at, deleted_at)
            VALUES
                (COALESCE(@Id::bigint, nextval(pg_get_serial_sequence('tags', 'id'))),
                 @PublicId, @SpaceId, @Name, @NormalizedName, @Color, @Status::tag_status_t, @CreatedByUserId,
                 @AutoTagKey, @Version, @CreatedAt, @UpdatedAt, @DeletedAt)
            RETURNING id;
            """, new
        {
            Id = id,
            PublicId = tagPublicId,
            SpaceId = spaceId,
            Name = name,
            NormalizedName = storedNormalizedName,
            Color = color,
            Status = FolderRepositoryTestDatabase.ToLabel(status),
            CreatedByUserId = createdByUserId,
            AutoTagKey = autoTagKey,
            Version = version,
            CreatedAt = created,
            UpdatedAt = updated,
            DeletedAt = deleted,
        });
        if (id is not null)
        {
            await sql.ExecuteAsync(
                "SELECT setval(pg_get_serial_sequence('tags', 'id'), (SELECT MAX(id) FROM tags))");
        }

        return new SeededTag(
            insertedId,
            tagPublicId,
            spaceId,
            name,
            storedNormalizedName,
            color,
            status,
            createdByUserId,
            autoTagKey,
            version,
            created,
            updated,
            deleted);
    }

    private const string TagSelect = """
        SELECT id AS "Id", public_id AS "PublicId", space_id AS "SpaceId", name AS "Name",
               normalized_name AS "NormalizedName", color AS "Color", status::text AS "Status",
               created_by_user_id AS "CreatedByUserId", auto_tag_key AS "AutoTagKey", version AS "Version",
               created_at AS "CreatedAt", updated_at AS "UpdatedAt", deleted_at AS "DeletedAt"
        FROM tags
        """;

    private const string FileTagSelect = """
        SELECT id AS "Id", space_id AS "SpaceId", mount_id AS "MountId", file_id AS "FileId",
               tag_id AS "TagId", created_by_user_id AS "CreatedByUserId", created_at AS "CreatedAt",
               deleted_at AS "DeletedAt"
        FROM file_tags
        """;
}
