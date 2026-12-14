using CloudSharp.Core.Abstractions.Persistence.Files;
using FluentResults;

namespace CloudSharp.Core.Tests.UseCases.Shares;

internal sealed class RecordingFileAccessReader : IFileAccessReader
{
    public FileAccessReadSnapshot? Snapshot { get; set; }
    public IError? Failure { get; set; }
    public List<(long MountId, Guid FilePublicId)> PublicReads { get; } = [];
    public List<long> InternalReads { get; } = [];

    public Task<Result<FileAccessReadSnapshot?>> FindByPublicIdAsync(
        long mountId, Guid filePublicId, CancellationToken cancellationToken = default)
    {
        PublicReads.Add((mountId, filePublicId));
        return ReadAsync();
    }

    public Task<Result<FileAccessReadSnapshot?>> FindByIdAsync(long fileId, CancellationToken cancellationToken = default)
    {
        InternalReads.Add(fileId);
        return ReadAsync();
    }

    private Task<Result<FileAccessReadSnapshot?>> ReadAsync() =>
        Task.FromResult(Failure is { } failure ? Result.Fail<FileAccessReadSnapshot?>(failure) : Result.Ok(Snapshot));
}
