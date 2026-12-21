using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.FileAnalyses;

internal sealed class FileAnalysisWriter(AppDbContext db) : IFileAnalysisWriter
{
    public Task<Result> AddAsync(FileAnalysis analysis, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        db.RequireTransaction(cancellationToken);
        if (analysis.Id != 0) throw new ArgumentException("Expected a new analysis.", nameof(analysis));

        db.FileAnalyses.Add(FileAnalysisEntity.FromDomain(analysis));
        db.Events.Capture(analysis);
        return Task.FromResult(Result.Ok());
    }

    public Task<Result> UpdateAsync(
        FileAnalysis analysis, FileAnalysisStatus expectedStatus, Guid? expectedJobId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        db.RequireTransaction(cancellationToken);
        if (analysis.Id <= 0) throw new InvalidOperationException("An existing analysis is required.");

        var row = db.FileAnalyses.Local.FirstOrDefault(x => x.Id == analysis.Id);
        if (row is null)
        {
            row = FileAnalysisEntity.FromDomain(analysis);
            db.FileAnalyses.Attach(row);
        }
        else
        {
            if (row.PublicId != analysis.PublicId) throw new InvalidOperationException("The tracked analysis differs.");
            row.UpdateFrom(analysis);
        }

        var entry = db.Entry(row);
        entry.Property(x => x.Status).OriginalValue = expectedStatus;
        entry.Property(x => x.JobId).OriginalValue = expectedJobId;
        entry.Property(x => x.Status).IsModified = true;
        entry.Property(x => x.JobId).IsModified = true;
        entry.Property(x => x.ResultJson).IsModified = true;
        entry.Property(x => x.ErrorCode).IsModified = true;
        entry.Property(x => x.Attempt).IsModified = true;
        entry.Property(x => x.StartedAt).IsModified = true;
        entry.Property(x => x.CompletedAt).IsModified = true;
        db.Events.Capture(analysis);
        return Task.FromResult(Result.Ok());
    }
}
