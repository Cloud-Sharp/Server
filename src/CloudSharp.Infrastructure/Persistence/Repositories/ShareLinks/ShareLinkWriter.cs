using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.ShareLinks;

internal sealed class ShareLinkWriter(AppDbContext db) : IShareLinkWriter
{
    public async Task<Result<long>> AddAsync(ShareLink link, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(link);
        db.RequireTransaction(cancellationToken);
        if (link.Id != 0) throw new ArgumentException("Expected a new share link.", nameof(link));

        var id = await db.ReserveIdentityAsync("share_links", cancellationToken);
        if (id.IsFailed) return id;

        var row = ShareLinkEntity.FromDomain(link);
        row.Id = id.Value;
        db.ShareLinks.Add(row);
        db.Events.Capture(link, row.Id);
        return id;
    }

    public Task<Result> UpdateAsync(
        ShareLink link, long expectedVersion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(link);
        db.RequireTransaction(cancellationToken);
        if (link.Id <= 0) throw new InvalidOperationException("An existing link is required.");

        var row = db.ShareLinks.Local.FirstOrDefault(x => x.Id == link.Id);
        if (row is null)
        {
            row = ShareLinkEntity.FromDomain(link);
            db.ShareLinks.Attach(row);
        }
        else
        {
            if (row.PublicId != link.PublicId) throw new InvalidOperationException("The tracked link differs.");
            row.UpdateFrom(link);
        }

        // 별도 갱신되는 다운로드 통계와 last_accessed_at을 UPDATE에 포함하지 않는다.
        var entry = db.Entry(row);
        entry.Property(x => x.Version).OriginalValue = expectedVersion;
        entry.Property(x => x.Version).IsModified = true;
        entry.Property(x => x.Status).IsModified = true;
        entry.Property(x => x.Title).IsModified = true;
        entry.Property(x => x.PasswordHash).IsModified = true;
        entry.Property(x => x.AllowPreview).IsModified = true;
        entry.Property(x => x.AllowDownload).IsModified = true;
        entry.Property(x => x.ExpiresAt).IsModified = true;
        entry.Property(x => x.MaxDownloadCount).IsModified = true;
        entry.Property(x => x.UpdatedAt).IsModified = true;
        entry.Property(x => x.DisabledAt).IsModified = true;
        entry.Property(x => x.RevokedAt).IsModified = true;
        db.Events.Capture(link);
        return Task.FromResult(Result.Ok());
    }
}
