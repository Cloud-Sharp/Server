using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.TestSupport.Fakes;
using FluentResults;

namespace CloudSharp.Core.Tests.UseCases.Tags;

internal sealed class RecordingTagStore(FakePersistenceSession? session = null)
    : ITagReader, ITagNameConflictReader, ITagWriter
{
    private readonly List<Tag> stored = [];

    public List<(long SpaceId, Guid TagPublicId)> Reads { get; } = [];
    public List<(long SpaceId, Guid[] PublicIds)> UpdateReads { get; } = [];
    public List<(long SpaceId, Guid[] PublicIds)> SharedReads { get; } = [];
    public List<(long SpaceId, string Name, long? ExcludedId)> NameChecks { get; } = [];
    public List<Tag> Adds { get; } = [];
    public List<(Tag Tag, long ExpectedVersion)> Updates { get; } = [];
    public IError? ReadFailure { get; set; }

    public void Seed(params Tag[] tags) => stored.AddRange(tags);

    public Task<Result<Tag?>> ReadAsync(long spaceId, Guid tagPublicId, CancellationToken cancellationToken = default)
    {
        Reads.Add((spaceId, tagPublicId));
        var tag = stored.SingleOrDefault(tag => tag.SpaceId == spaceId && tag.PublicId == tagPublicId);
        return Task.FromResult(ReadFailure is { } failure
            ? Result.Fail<Tag?>(failure)
            : Result.Ok(tag is null ? null : TagTestData.Copy(tag)));
    }

    public Task<Result<IReadOnlyList<Tag>>> ReadForUpdateAsync(
        long spaceId,
        IReadOnlyCollection<Guid> tagPublicIds,
        CancellationToken cancellationToken = default) =>
        ReadLocked(spaceId, tagPublicIds, UpdateReads, activeOnly: false);

    public Task<Result<IReadOnlyList<Tag>>> ReadActiveForShareAsync(
        long spaceId,
        IReadOnlyCollection<Guid> tagPublicIds,
        CancellationToken cancellationToken = default) =>
        ReadLocked(spaceId, tagPublicIds, SharedReads, activeOnly: true);

    public Task<Result<bool>> ExistsAsync(
        long spaceId,
        string normalizedName,
        long? excludedTagId,
        CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        NameChecks.Add((spaceId, normalizedName, excludedTagId));
        return Task.FromResult(Result.Ok(stored.Any(tag =>
            tag.SpaceId == spaceId && tag.Status == TagStatus.Active
            && tag.NormalizedName == normalizedName && tag.Id != excludedTagId)));
    }

    public Task<Result> AddAsync(Tag tag, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        Adds.Add(TagTestData.Copy(tag));
        return Task.FromResult(Result.Ok());
    }

    public Task<Result> UpdateAsync(Tag tag, long expectedVersion, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        Updates.Add((TagTestData.Copy(tag), expectedVersion));
        return Task.FromResult(Result.Ok());
    }

    private Task<Result<IReadOnlyList<Tag>>> ReadLocked(
        long spaceId,
        IReadOnlyCollection<Guid> tagPublicIds,
        List<(long SpaceId, Guid[] PublicIds)> reads,
        bool activeOnly)
    {
        RequireTransaction();
        reads.Add((spaceId, tagPublicIds.ToArray()));
        if (ReadFailure is { } failure)
        {
            return Task.FromResult(Result.Fail<IReadOnlyList<Tag>>(failure));
        }

        IReadOnlyList<Tag> found = stored
            .Where(tag => tag.SpaceId == spaceId && tagPublicIds.Contains(tag.PublicId))
            .Where(tag => !activeOnly || tag.Status == TagStatus.Active)
            .OrderBy(tag => tag.Id)
            .Select(TagTestData.Copy)
            .ToArray();
        return Task.FromResult(Result.Ok(found));
    }

    private void RequireTransaction()
    {
        if (session?.IsTransactionActive != true)
        {
            throw new InvalidOperationException("Tag persistence requires an active transaction.");
        }
    }
}
