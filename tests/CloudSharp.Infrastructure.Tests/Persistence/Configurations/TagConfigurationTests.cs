using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Configurations;

[TestFixture]
public sealed class TagConfigurationTests
{
    [Test]
    public void GenerateCreateScript_ShouldDeclareTagAndFileTagSchema()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:PostgreSql"] = "Host=localhost;Database=cloudsharp_tag_model_tests;Username=postgres",
            })
            .Build();
        using var provider = new ServiceCollection().AddPostgreSqlPersistence(configuration).BuildServiceProvider();
        using var scope = provider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var script = context.Database.GenerateCreateScript();

        Assert.Multiple(() =>
        {
            Assert.That(script, Does.Contain("CREATE TYPE tag_status_t AS ENUM ('ACTIVE', 'DELETED')"));
            Assert.That(script, Does.Contain("status tag_status_t NOT NULL DEFAULT 'ACTIVE'"));
            Assert.That(script, Does.Contain("normalized_name character varying(30) NOT NULL"));
            Assert.That(script, Does.Contain("color character(7) NOT NULL"));
            Assert.That(script, Does.Contain("auto_tag_key character varying(64)"));
            Assert.That(script, Does.Contain("CONSTRAINT ak_tags_id_space UNIQUE (id, space_id)"));
            Assert.That(script, Does.Contain("CONSTRAINT chk_tags_name_not_blank CHECK (btrim(name) <> '' AND btrim(normalized_name) <> '')"));
            Assert.That(script, Does.Contain("CONSTRAINT chk_tags_color CHECK (color ~ '^#[0-9A-Fa-f]{6}$')"));
            Assert.That(script, Does.Contain("CONSTRAINT chk_tags_version_positive CHECK (version > 0)"));
            Assert.That(script, Does.Contain("CONSTRAINT chk_tags_deleted_at CHECK ((status = 'DELETED') = (deleted_at IS NOT NULL))"));
            Assert.That(script, Does.Contain("CREATE UNIQUE INDEX ux_tags_public_id ON tags (public_id)"));
            Assert.That(script, Does.Contain(
                "CREATE UNIQUE INDEX ux_tags_space_name ON tags (space_id, normalized_name) WHERE status = 'ACTIVE'"));
            Assert.That(script, Does.Contain(
                "CREATE UNIQUE INDEX ux_tags_space_auto_tag_key ON tags (space_id, auto_tag_key) WHERE auto_tag_key IS NOT NULL"));
            Assert.That(script, Does.Contain(
                "CREATE INDEX idx_tags_space_status_name ON tags (space_id, status, normalized_name)"));
            Assert.That(script, Does.Contain(
                "CREATE INDEX idx_tags_space_status_created ON tags (space_id, status, created_at, public_id)"));
            Assert.That(script, Does.Contain("CREATE INDEX idx_tags_deleted_at ON tags (deleted_at) WHERE status = 'DELETED'"));
            Assert.That(script, Does.Contain(
                "CREATE UNIQUE INDEX ux_file_tags_file_tag_live ON file_tags (file_id, tag_id) WHERE deleted_at IS NULL"));
            Assert.That(script, Does.Contain(
                "CREATE INDEX idx_file_tags_tag_mount_file ON file_tags (tag_id, mount_id, file_id) WHERE deleted_at IS NULL"));
            Assert.That(context.Tags.EntityType.FindProperty(nameof(TagEntity.Version))!.IsConcurrencyToken, Is.True);
        });
    }
}
