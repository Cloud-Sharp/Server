using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.TestSupport.Fakes;
using FluentResults;

namespace CloudSharp.Core.Tests.UseCases.Shares;

internal sealed class RecordingShareLinkStore(FakePersistenceSession? session = null)
    : IShareLinkReader, IShareLinkListReader, IShareLinkMaintenanceReader, IShareLinkWriter, IShareLinkEventWriter
{
    public ShareLinkReadSnapshot? Detail { get; set; }
    public ShareLinkReadPage Page { get; set; } = new([], null);
    public IReadOnlyList<ShareLink> DueLinks { get; set; } = [];
    public IError? ReadFailure { get; set; }
    public IError? EventFailure { get; set; }

    public List<(long MountId, Guid ShareLinkPublicId)> DetailReads { get; } = [];
    public List<ShareLinkListCriteria> PageReads { get; } = [];
    public List<(DateTimeOffset Now, int BatchSize)> DueReads { get; } = [];
    public List<ShareLink> Adds { get; } = [];
    public List<(ShareLink Link, long ExpectedVersion)> Updates { get; } = [];
    public List<(ShareLinkEventKind Kind, Guid ShareLinkPublicId)> Events { get; } = [];

    public Task<Result<ShareLinkReadSnapshot?>> ReadAsync(
        long mountId, Guid shareLinkPublicId, CancellationToken cancellationToken = default)
    {
        DetailReads.Add((mountId, shareLinkPublicId));
        return Task.FromResult(ReadFailure is { } failure
            ? Result.Fail<ShareLinkReadSnapshot?>(failure)
            : Result.Ok(Detail is { } row ? row with { Link = ShareTestData.Copy(row.Link) } : null));
    }

    public Task<Result<ShareLinkReadPage>> ReadPageAsync(
        ShareLinkListCriteria criteria, CancellationToken cancellationToken = default)
    {
        PageReads.Add(criteria);
        return Task.FromResult(ReadFailure is { } failure ? Result.Fail<ShareLinkReadPage>(failure) : Result.Ok(Page));
    }

    public Task<Result<IReadOnlyList<ShareLink>>> ReadDueAsync(
        DateTimeOffset now, int batchSize, CancellationToken cancellationToken = default)
    {
        DueReads.Add((now, batchSize));
        return Task.FromResult(Result.Ok<IReadOnlyList<ShareLink>>(DueLinks.Select(ShareTestData.Copy).ToArray()));
    }

    public Task<Result<long>> AddAsync(ShareLink link, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        Adds.Add(ShareTestData.Copy(link));
        return Task.FromResult(Result.Ok(501L));
    }

    public Task<Result> UpdateAsync(
        ShareLink link, long expectedVersion, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        Updates.Add((ShareTestData.Copy(link), expectedVersion));
        return Task.FromResult(Result.Ok());
    }

    public Task<Result> AddAsync(
        ShareLinkEventKind kind, Guid shareLinkPublicId, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        Events.Add((kind, shareLinkPublicId));
        return Task.FromResult(EventFailure is { } failure ? Result.Fail(failure) : Result.Ok());
    }

    private void RequireTransaction()
    {
        if (session?.IsTransactionActive != true)
        {
            throw new InvalidOperationException("Share link writes require an active transaction.");
        }
    }
}
