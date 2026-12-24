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
    public void GenerateCreateScript_ShouldDeclareFileAndAnalysisSchema()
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
                "CREATE INDEX idx_entries_mount_parent_updated ON directory_entries (mount_id, parent_folder_id, entry_type, updated_at, public_id) " +
                "WHERE lifecycle_status IN ('ACTIVE', 'TRASHING', 'RESTORING')"));
            Assert.That(script, Does.Contain(
                "CREATE INDEX idx_entries_trashed_at ON directory_entries (trashed_at, id) WHERE lifecycle_status = 'TRASHED'"));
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
            Assert.That(script, Does.Contain(
                "CREATE TYPE analysis_type_t AS ENUM ('MALWARE_SCAN', 'METADATA', 'THUMBNAIL')"));
            Assert.That(script, Does.Contain(
                "CREATE TYPE analysis_status_t AS ENUM ('COMPLETED', 'FAILED', 'PARTIAL', 'PENDING', 'PROCESSING')"));
            Assert.That(script, Does.Contain("status analysis_status_t NOT NULL DEFAULT 'PENDING'"));
            Assert.That(script, Does.Contain("execution_sequence integer NOT NULL DEFAULT 1"));
            Assert.That(script, Does.Contain("attempt integer NOT NULL DEFAULT 0"));
            Assert.That(script, Does.Contain("result_json jsonb"));
            Assert.That(script, Does.Contain("CONSTRAINT pk_file_analyses PRIMARY KEY (id)"));
            Assert.That(script, Does.Contain("CONSTRAINT ak_file_analyses_id_file UNIQUE (id, file_id)"));
            Assert.That(script, Does.Contain(
                "CONSTRAINT fk_file_analyses_file FOREIGN KEY (file_id, mount_id) REFERENCES files (id, mount_id) ON DELETE RESTRICT"));
            Assert.That(script, Does.Contain(
                "CONSTRAINT fk_files_latest_metadata_analysis FOREIGN KEY (latest_metadata_analysis_id, id) REFERENCES file_analyses (id, file_id) ON DELETE RESTRICT"));
            Assert.That(script, Does.Contain(
                "CONSTRAINT fk_files_latest_thumbnail_analysis FOREIGN KEY (latest_thumbnail_analysis_id, id) REFERENCES file_analyses (id, file_id) ON DELETE RESTRICT"));
            Assert.That(script, Does.Contain("CHECK (schema_version > 0)"));
            Assert.That(script, Does.Contain("CHECK (execution_sequence > 0)"));
            Assert.That(script, Does.Contain("CHECK (attempt >= 0)"));
            Assert.That(script, Does.Contain("CHECK (status <> 'PROCESSING' OR started_at IS NOT NULL)"));
            Assert.That(script, Does.Contain(
                "CHECK (status NOT IN ('COMPLETED', 'PARTIAL') OR (result_json IS NOT NULL AND completed_at IS NOT NULL))"));
            Assert.That(script, Does.Contain(
                "CHECK (status <> 'FAILED' OR (error_code IS NOT NULL AND completed_at IS NOT NULL))"));
            Assert.That(script, Does.Contain(
                "CHECK (status <> 'PENDING' OR (started_at IS NULL AND completed_at IS NULL))"));
            Assert.That(script, Does.Contain(
                "CREATE UNIQUE INDEX ux_file_analyses_public_id ON file_analyses (public_id)"));
            Assert.That(script, Does.Contain(
                "CREATE UNIQUE INDEX ux_file_analyses_execution ON file_analyses (file_id, analysis_type, execution_sequence)"));
            Assert.That(script, Does.Contain(
                "CREATE UNIQUE INDEX ux_file_analyses_job_id ON file_analyses (job_id) WHERE job_id IS NOT NULL"));
            Assert.That(script, Does.Contain(
                "CREATE INDEX idx_file_analyses_latest ON file_analyses (file_id, analysis_type, status, execution_sequence DESC)"));
            Assert.That(script, Does.Contain(
                "CREATE INDEX idx_file_analyses_pending ON file_analyses (status, created_at, id)"));
            Assert.That(script, Does.Contain(
                "CREATE INDEX idx_file_analyses_waiting_scan ON file_analyses (created_at, id) WHERE analysis_type = 'MALWARE_SCAN' AND status IN ('PENDING', 'PROCESSING')"));
            Assert.That(script, Does.Contain(
                "CREATE INDEX idx_file_analyses_failed_admin ON file_analyses (completed_at DESC, public_id DESC) WHERE status IN ('FAILED', 'PARTIAL')"));
            Assert.That(script, Does.Contain(
                "CREATE INDEX idx_file_analyses_mount_type_status ON file_analyses (mount_id, analysis_type, status)"));
        });
    }
}
