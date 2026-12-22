using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Transactions;
using Dapper;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.FileAnalyses;

/// <summary>옮겼는지를 바로 돌려줘야 하므로 조건부 UPDATE를 현재 트랜잭션에서 즉시 실행한다.</summary>
internal sealed class FileAnalysisResultPointerWriter(AppDbContext db, DapperDbSession session)
    : IFileAnalysisResultPointerWriter
{
    // 파일을 바꾸는 저장은 directory_entries, files 순서로 잠근다. 포인터가 files부터 잠그면 같은 파일의 검사 판정과
    // 교착되므로 항목 행을 먼저 잠근다. 잠금을 얻은 뒤의 문장은 먼저 커밋된 포인터를 본다.
    private const string LockEntrySql = "SELECT 1 FROM directory_entries WHERE id = @FileId FOR NO KEY UPDATE";

    public async Task<Result<FileAnalysisResultPointerUpdate>> TryAdvanceAsync(
        FileAnalysis analysis, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        db.RequireTransaction(cancellationToken);
        if (analysis.Id <= 0 || analysis.Status is not (FileAnalysisStatus.Completed or FileAnalysisStatus.Partial))
            throw new ArgumentException("Expected a stored analysis with a result.", nameof(analysis));

        var sql = analysis.AnalysisType switch
        {
            FileAnalysisType.Metadata => AdvanceSql("latest_metadata_analysis_id"),
            FileAnalysisType.Thumbnail => AdvanceSql("latest_thumbnail_analysis_id"),
            _ => throw new ArgumentException("This analysis type has no result pointer.", nameof(analysis)),
        };
        var parameters = new { analysis.FileId, analysis.MountId, AnalysisId = analysis.Id, analysis.ExecutionSequence };
        try
        {
            await session.Connection.ExecuteAsync(
                session.CreateCommand(LockEntrySql, parameters, cancellationToken: cancellationToken));
            var wasEmpty = await session.Connection.QuerySingleOrDefaultAsync<bool?>(
                session.CreateCommand(sql, parameters, cancellationToken: cancellationToken));
            return Result.Ok(new FileAnalysisResultPointerUpdate(wasEmpty.HasValue, wasEmpty ?? false));
        }
        catch (Exception exception) when (PostgresAvailabilityErrors.IsDependencyUnavailable(exception))
        {
            return Result.Fail<FileAnalysisResultPointerUpdate>(CommonError.DependencyUnavailable());
        }
    }

    private static string AdvanceSql(string pointer) => $"""
        UPDATE files AS file
           SET {pointer} = @AnalysisId
          FROM files AS previous
          LEFT JOIN file_analyses AS reflected ON reflected.id = previous.{pointer}
         WHERE file.id = @FileId AND file.mount_id = @MountId AND previous.id = file.id
           AND (reflected.id IS NULL OR reflected.execution_sequence < @ExecutionSequence)
        RETURNING previous.{pointer} IS NULL
        """;
}
