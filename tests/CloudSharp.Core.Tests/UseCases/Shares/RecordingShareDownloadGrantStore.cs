using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using FluentResults;

namespace CloudSharp.Core.Tests.UseCases.Shares;

internal sealed class RecordingShareDownloadGrantStore : IShareDownloadGrantStore
{
    private readonly HashSet<Guid> _attempted = [];
    private readonly HashSet<Guid> _completed = [];

    public IError? StoreFailure { get; set; }
    public List<ShareDownloadGrantRegistration> Registrations { get; } = [];
    public List<Guid> AttemptMarks { get; } = [];
    public List<Guid> CompletionMarks { get; } = [];

    public Task<Result> StoreAsync(ShareDownloadGrantRegistration grant, CancellationToken cancellationToken = default)
    {
        Registrations.Add(grant);
        return Task.FromResult(StoreFailure is { } failure ? Result.Fail(failure) : Result.Ok());
    }

    public Task<Result<bool>> TryMarkAttemptAsync(Guid grantId, CancellationToken cancellationToken = default)
    {
        AttemptMarks.Add(grantId);
        return Task.FromResult(Result.Ok(_attempted.Add(grantId)));
    }

    public Task<Result<bool>> TryMarkCompletionAsync(Guid grantId, CancellationToken cancellationToken = default)
    {
        CompletionMarks.Add(grantId);
        return Task.FromResult(Result.Ok(_completed.Add(grantId)));
    }
}
