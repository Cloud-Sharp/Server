using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Configurations;

[TestFixture]
public sealed class ShareLinkConfigurationTests
{
    [Test]
    public void GenerateCreateScript_ShouldDeclareShareLinkSchema()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:PostgreSql"] = "Host=localhost;Database=cloudsharp_share_link_model_tests;Username=postgres",
            })
            .Build();
        using var provider = new ServiceCollection().AddPostgreSqlPersistence(configuration).BuildServiceProvider();
        using var scope = provider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var script = context.Database.GenerateCreateScript();

        Assert.Multiple(() =>
        {
            Assert.That(script, Does.Contain("CREATE TYPE share_link_status_t AS ENUM ('ACTIVE', 'DISABLED', 'EXPIRED', 'REVOKED')"));
            Assert.That(script, Does.Contain("CREATE TYPE target_type_t AS ENUM ('FILE', 'FOLDER')"));
            Assert.That(script, Does.Contain("token_hash character varying(128) NOT NULL"));
            Assert.That(script, Does.Contain("title character varying(255),"));
            Assert.That(script, Does.Contain("password_hash character varying(512),"));

            // 목록 정렬, 대상별 조회와 만료 처리에 쓰는 인덱스다.
            Assert.That(script, Does.Contain("CREATE UNIQUE INDEX ux_share_links_public_id ON share_links (public_id)"));
            Assert.That(script, Does.Contain("CREATE UNIQUE INDEX ux_share_links_token_hash ON share_links (token_hash)"));
            Assert.That(script, Does.Contain(
                "CREATE INDEX idx_share_links_listing ON share_links (mount_id, status, created_at DESC, id DESC)"));
            Assert.That(script, Does.Contain(
                "CREATE INDEX idx_share_links_file ON share_links (file_id, status) WHERE file_id IS NOT NULL"));
            Assert.That(script, Does.Contain(
                "CREATE INDEX idx_share_links_folder ON share_links (folder_id, status) WHERE folder_id IS NOT NULL"));
            Assert.That(script, Does.Contain(
                "CREATE INDEX idx_share_links_expiration ON share_links (status, expires_at) WHERE expires_at IS NOT NULL"));
            Assert.That(script, Does.Contain(
                "CREATE INDEX idx_share_links_creator ON share_links (created_by_user_id, created_at DESC)"));
            Assert.That(context.ShareLinks.EntityType.FindProperty(nameof(ShareLinkEntity.Version))!.IsConcurrencyToken, Is.True);
        });
    }
}
