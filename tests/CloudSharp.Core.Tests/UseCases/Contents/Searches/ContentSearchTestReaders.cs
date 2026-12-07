using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Persistence.Mounts;
using CloudSharp.Core.Abstractions.Persistence.Spaces;
using CloudSharp.Core.Tests.UseCases.Files;
using CloudSharp.Core.UseCases.Contents.Searches;
using FluentResults;
using NUnit.Framework;

namespace CloudSharp.Core.Tests.UseCases.Contents.Searches;

internal sealed class ContentSearchTestReaders(params ContentEntryReadPage[] pages)
    : IContentSearchReader, IFolderAncestryBatchReader
{
    private readonly Queue<ContentEntryReadPage> _pages = new(pages);

    public List<SearchRead> SearchReads { get; } = [];
    public List<(long SpaceId, long[] FolderIds)> AncestryReads { get; } = [];
    public Dictionary<long, IReadOnlyList<FolderAncestor>> AncestorChains { get; } = [];
    public RecordingFileAnnotationReader Annotations { get; } = new();
    public RecordingMalwareScanPolicyReader ScanPolicy { get; } = new();
    public IError? SearchFailure { get; set; }
    public IError? AncestryFailure { get; set; }

    public SearchMountContentUseCase MountUseCase() => new(this, this, Annotations, ScanPolicy);

    public SearchSpaceContentUseCase SpaceUseCase(
        ISpaceAuthorizationReader authorizationReader,
        IMountListCandidateReader candidateReader) =>
        new(authorizationReader, candidateReader, this, this, Annotations, ScanPolicy);

    public Task<Result<ContentEntryReadPage>> ReadAsync(
        long spaceId,
        IReadOnlyCollection<long> mountIds,
        ContentSearchReadCriteria criteria,
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default)
    {
        SearchReads.Add(new SearchRead(spaceId, mountIds.ToArray(), criteria, cursor, limit));
        if (SearchFailure is { } failure)
        {
            return Task.FromResult(Result.Fail<ContentEntryReadPage>(failure));
        }

        var page = _pages.TryDequeue(out var supplied) ? supplied : new ContentEntryReadPage([], null);
        return Task.FromResult(Result.Ok(page));
    }

    public Task<Result<IReadOnlyDictionary<long, IReadOnlyList<FolderAncestor>>>> ReadAsync(
        long spaceId,
        IReadOnlyCollection<long> folderIds,
        CancellationToken cancellationToken = default)
    {
        AncestryReads.Add((spaceId, folderIds.ToArray()));
        if (AncestryFailure is { } failure)
        {
            return Task.FromResult(Result.Fail<IReadOnlyDictionary<long, IReadOnlyList<FolderAncestor>>>(failure));
        }

        IReadOnlyDictionary<long, IReadOnlyList<FolderAncestor>> chains =
            AncestorChains.Where(chain => folderIds.Contains(chain.Key)).ToDictionary();
        return Task.FromResult(Result.Ok(chains));
    }

    public void AssertNoReads()
    {
        Assert.That(SearchReads, Is.Empty);
        AssertNoProjectionReads();
    }

    public void AssertNoProjectionReads()
    {
        Assert.That(AncestryReads, Is.Empty);
        Assert.That(Annotations.Reads, Is.Empty);
        Assert.That(ScanPolicy.ReadCount, Is.Zero);
    }

    public sealed record SearchRead(
        long SpaceId,
        long[] MountIds,
        ContentSearchReadCriteria Criteria,
        string? Cursor,
        int Limit);
}
