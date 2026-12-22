using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Core.UseCases.Trash;
using Microsoft.Extensions.DependencyInjection;

namespace CloudSharp.Benchmarks.Sql.Scenarios.TrashPorts;

/// <summary>
/// TR-06이 batch마다 부르는 조회(RP-70~72)를, 처리 단계가 서로 다른 큰 트리에서 측정한다. 같은 batch 크기로 처리해도
/// 앞에서 끝낸 폴더를 매번 지나가므로, 트리 끝으로 갈수록 드는 비용을 함께 본다. FA-02의 포인터 갱신(RP-68)도 잰다.
/// [Trash Repository](../../../../docs/repositories/trash-repositories.md)
/// </summary>
internal sealed class TrashPortsScenario : SqlBenchScenario
{
    public override string Name => "trash-ports";

    public override string Description =>
        "Trash worker ports RP-70~72 on 5k-folder trees and 50k-file folders stopped halfway through TRASH, RESTORE and PURGE, "
        + "plus the analysis result pointer RP-68, next to finished operations, other files and a second Mount.";

    public override string SeedFile => "Scenarios/TrashPorts/seed.sql";

    public override IReadOnlyDictionary<string, string> DefaultParameters { get; } = new Dictionary<string, string>
    {
        ["folders_per_tree"] = "5000",
        ["files_per_folder"] = "5",
        ["wide_files"] = "50000",
        ["other_files"] = "50000",
        ["other_mount_files"] = "100000",
    };

    public override void Define(ScenarioBuilder builder, ScenarioParameters parameters)
    {
        Tree("rp-72-trash-first", "TRASH, nothing moved yet", 30001, TrashOperationType.Trash, 1);
        Tree("rp-72-trash-half", "TRASH, every folder and half of the files moved", 30002, TrashOperationType.Trash, 2);
        Tree("rp-72-trash-done", "TRASH, nothing left (full walk)", 30003, TrashOperationType.Trash, 3)
            .ExpectIndex("idx_entries_child_folders").ExpectMaxSharedBuffers(35_000);
        Tree("rp-72-restore-half", "RESTORE, every folder and half of the files restored", 30005, TrashOperationType.Restore, 4,
            original: 30004);
        Tree("rp-72-purge-half", "PURGE, half of the folders purged with their files", 30006, TrashOperationType.Purge, 5);
        Tree("rp-72-purge-folders", "PURGE, every file and half of the folders purged", 30007, TrashOperationType.Purge, 6);
        Tree("rp-72-trash-wide", "TRASH, 80% of one 50k-file folder moved", 30008, TrashOperationType.Trash, 7)
            .ExpectMaxSharedBuffers(800);
        Tree("rp-72-purge-wide", "PURGE, 80% of one 50k-file folder purged", 30009, TrashOperationType.Purge, 8)
            .ExpectIndex("idx_entries_parent_status").ExpectMaxSharedBuffers(800);

        builder.Port("rp-70-earlier-200-unfinished", "RP-70 HasEarlierUnfinishedDescendantAsync: 200 unfinished operations elsewhere",
                (services, cancellationToken) => services.GetRequiredService<ITrashOperationReader>()
                    .HasEarlierUnfinishedDescendantAsync(Operation(30001, TrashOperationType.Trash, 1), cancellationToken))
            .ExpectStatementCount(1);
        builder.Port("rp-71-waiting-none", "RP-71 ReadWaitingOnAsync: a file at depth 4 with no waiting ancestor operation",
                (services, cancellationToken) => services.GetRequiredService<ITrashOperationReader>()
                    .ReadWaitingOnAsync(Operation(20001, TrashOperationType.Trash, 0) with { TargetEntryId = 30_040_000 },
                        cancellationToken))
            .ExpectStatementCount(1);
        builder.PortInRollbackTransaction("rp-68-first-pointer", "RP-68 TryAdvanceAsync: first metadata result of a file",
            (services, cancellationToken) => services.GetRequiredService<IFileAnalysisResultPointerWriter>()
                .TryAdvanceAsync(Metadata, cancellationToken));

        BenchCase Tree(string id, string title, long operation, TrashOperationType type, int tree, long? original = null) =>
            builder.Port(id, $"RP-72 ReadBatchAsync: {title}",
                (services, cancellationToken) => services.GetRequiredService<ITrashTreeReader>()
                    .ReadBatchAsync(Operation(operation, type, tree), original, cancellationToken));
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 22, 0, 0, 0, TimeSpan.Zero);

    private static readonly FileAnalysis Metadata = FileAnalysis.Reconstitute(
        40_000, Guid.CreateVersion7(), 30_040_000, 1, 1, FileAnalysisType.Metadata, FileAnalysisStatus.Completed, 1, null, null, 1,
        null, """{"magikaGroup":"code"}""", null, 1, Now, Now, Now);

    private static TrashOperationSnapshot Operation(long id, TrashOperationType type, int tree) =>
        new(id, Guid.CreateVersion7(), 1, 1, null, type, tree * 1_000_000L,
            new TrashTarget(ContentEntryType.Folder, Guid.CreateVersion7()), TrashOperationStatus.Processing, 0, 1, null, Now, Now);
}
