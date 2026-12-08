using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.TestSupport.Fakes;
using FluentResults;

namespace CloudSharp.Core.Tests.UseCases.Tags;

internal sealed class RecordingFileTagStore(FakePersistenceSession session) : IFileTagReader, IFileTagWriter
{
    private readonly List<FileTag> stored = [];

    public List<long> Reads { get; } = [];
    public List<FileTag> Adds { get; } = [];
    public List<FileTag> Updates { get; } = [];
    public List<(long TagId, DateTimeOffset DeletedAt)> TagRemovals { get; } = [];
    public List<(long SourceId, long TargetId, DateTimeOffset DeletedAt)> Merges { get; } = [];
    public IError? RemoveByTagFailure { get; set; }
    public Func<long, IError?>? MergeFailure { get; set; }

    public void Seed(params FileTag[] links) => stored.AddRange(links);

    public Task<Result<IReadOnlyList<FileTag>>> ReadActiveAsync(long fileId, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        Reads.Add(fileId);
        IReadOnlyList<FileTag> links = stored.Where(link => link.FileId == fileId && link.DeletedAt is null)
            .Select(Copy)
            .ToArray();
        return Task.FromResult(Result.Ok(links));
    }

    public Task<Result> AddAsync(FileTag link, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        Adds.Add(Copy(link));
        return Task.FromResult(Result.Ok());
    }

    public Task<Result> UpdateAsync(FileTag link, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        Updates.Add(Copy(link));
        return Task.FromResult(Result.Ok());
    }

    public Task<Result> RemoveByTagAsync(long tagId, DateTimeOffset deletedAt, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        TagRemovals.Add((tagId, deletedAt));
        return Task.FromResult(RemoveByTagFailure is { } failure ? Result.Fail(failure) : Result.Ok());
    }

    public Task<Result> MergeByTagAsync(
        long sourceTagId,
        long targetTagId,
        DateTimeOffset deletedAt,
        CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        Merges.Add((sourceTagId, targetTagId, deletedAt));
        return Task.FromResult(MergeFailure?.Invoke(sourceTagId) is { } failure ? Result.Fail(failure) : Result.Ok());
    }

    private static FileTag Copy(FileTag link) =>
        FileTag.Reconstitute(link.Id, link.SpaceId, link.MountId, link.FileId, link.TagId, link.CreatedByUserId,
            link.CreatedAt, link.DeletedAt);

    private void RequireTransaction()
    {
        if (!session.IsTransactionActive)
        {
            throw new InvalidOperationException("File tag persistence requires an active transaction.");
        }
    }
}
