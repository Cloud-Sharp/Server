using CloudSharp.Infrastructure.Persistence.DbContext;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Configurations;

[TestFixture]
public sealed class FileConfigurationTests
{
    [Test]
    public void GenerateCreateScript_ShouldDeclareTheFileSubtypeConstraintsAndScanEnum()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:PostgreSql"] = "Host=localhost;Database=cloudsharp_file_model_tests;Username=postgres",
            })
            .Build();
        using var provider = new ServiceCollection().AddPostgreSqlPersistence(configuration).BuildServiceProvider();
        using var scope = provider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var script = context.Database.GenerateCreateScript();

        Assert.Multiple(() =>
        {
            Assert.That(script, Does.Contain(
                "CREATE TYPE file_scan_status_t AS ENUM ('FAILED', 'MALICIOUS', 'PASSED', 'PENDING', 'SKIPPED')"));
            Assert.That(script, Does.Contain("storage_provider character varying(30) NOT NULL DEFAULT 'local'"));
            Assert.That(script, Does.Contain("scan_status file_scan_status_t NOT NULL DEFAULT 'PENDING'"));
            Assert.That(script, Does.Contain("checksum_sha256 character(64)"));
            Assert.That(script, Does.Contain("CONSTRAINT pk_files PRIMARY KEY (id)"));
            Assert.That(script, Does.Contain("CONSTRAINT ak_files_id_mount UNIQUE (id, mount_id)"));
            Assert.That(script, Does.Contain(
                "CONSTRAINT fk_files_entry FOREIGN KEY (id, mount_id) REFERENCES directory_entries (id, mount_id) ON DELETE CASCADE"));
            Assert.That(script, Does.Contain("CONSTRAINT chk_files_size_bytes_non_negative CHECK (size_bytes >= 0)"));
            Assert.That(script, Does.Contain("CHECK (checksum_sha256 IS NULL OR checksum_sha256 ~ '^[0-9a-f]{64}$')"));
            Assert.That(script, Does.Contain("CHECK (malware_released_at IS NULL OR scan_status = 'MALICIOUS')"));
            Assert.That(script, Does.Contain(
                "CREATE UNIQUE INDEX ux_files_storage_provider_object_key ON files (storage_provider, storage_object_key)"));
            Assert.That(script, Does.Contain(
                "CREATE INDEX idx_files_checksum_sha256 ON files (checksum_sha256) WHERE checksum_sha256 IS NOT NULL"));
            Assert.That(script, Does.Contain("CREATE INDEX idx_files_scan_status ON files (scan_status, id)"));
        });
    }
}
