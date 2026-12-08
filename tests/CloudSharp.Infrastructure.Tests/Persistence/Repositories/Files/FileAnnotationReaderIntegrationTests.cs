using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Files;

[TestFixture]
[Explicit]
[Category("Integration")]
[Category("FileRepositoryContract")]
[NonParallelizable]
public sealed class FileAnnotationReaderIntegrationTests
{
    private FolderRepositoryTestDatabase? database;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        FileRepositoryContractGate.EnsureEnabled();
        database = new FolderRepositoryTestDatabase("cloudsharp_file_annotation_tests");
        await database.StartAsync();
    }

    [SetUp]
    public async Task SetUp() => await database!.ResetAsync();

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        if (database is not null)
        {
            await database.DisposeAsync();
        }
    }

    [Test]
    public async Task ReadAsync_RP_38_DB_01_WithoutAnalysisOrTags_ShouldOmitIdsOrReturnEmptySnapshots()
    {
        var first = await database!.InsertFileAsync(database.MountId, null, "First");
        var second = await database.InsertFileAsync(database.MountId, null, "Second");
        var missingId = Math.Max(first.Id, second.Id) + 1000;
        await using var scope = database.CreateScope();

        var result = await scope.FileAnnotations.ReadAsync([first.Id, second.Id, missingId]);

        var snapshots = FolderRepositoryAssertions.RequireSuccess(result);
        Assert.That(snapshots.ContainsKey(missingId), Is.False);
        foreach (var id in new[] { first.Id, second.Id })
        {
            if (!snapshots.TryGetValue(id, out var snapshot))
            {
                continue;
            }

            Assert.Multiple(() =>
            {
                Assert.That(snapshot.LatestMetadataStatus, Is.Null);
                Assert.That(snapshot.AppliedMetadata, Is.Null);
                Assert.That(snapshot.HasAppliedThumbnail, Is.False);
                Assert.That(snapshot.Tags, Is.Empty);
            });
        }
    }
}
