using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Domain.ShareLinks;
using FluentResults;

namespace CloudSharp.Core.UseCases.Shares.Expirations;

public sealed class ExpireShareLinksUseCase : IUseCase<ExpireShareLinksCommand, int>
{
    private IShareLinkMaintenanceReader Reader { get; } = null!;
    private IShareLinkWriter Writer { get; } = null!;
    private IShareLinkEventWriter Events { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; } = null!;

    public ExpireShareLinksUseCase() { }

    public ExpireShareLinksUseCase(
        IShareLinkMaintenanceReader reader,
        IShareLinkWriter writer,
        IShareLinkEventWriter events,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock)
    {
        Reader = reader;
        Writer = writer;
        Events = events;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
    }

    public async Task<Result<int>> ExecuteAsync(
        ExpireShareLinksCommand input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new ExpireShareLinksCommandValidator().Validate(input);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<int>();
        }

        if (Reader is null || Writer is null || Events is null || UnitOfWork is null
            || TransactionExecutor is null || Clock is null)
        {
            return Result.Fail<int>(CommonError.DependencyUnavailable());
        }

        var now = Clock.UtcNow;
        var readResult = await Reader.ReadDueAsync(now, input.BatchSize, cancellationToken);
        if (readResult.IsFailed)
        {
            return Result.Fail<int>(readResult.Errors);
        }

        var expired = 0;
        foreach (var link in readResult.Value)
        {
            // 같은 때의 사용자 변경은 batch를 멈추지 않고 건너뛰어 다음 실행에서 다시 보게 하고, 그 밖의 실패는 멈춘다.
            var stepResult = await TransactionExecutor.ExecuteAsync(
                ct => ExpireInTransactionAsync(link, now, ct),
                cancellationToken: cancellationToken);
            if (stepResult.IsFailed)
            {
                if (stepResult.Errors.Any(error => HasCode(error, ErrorCodes.Common.PreconditionFailed)))
                {
                    continue;
                }

                return Result.Fail<int>(stepResult.Errors);
            }

            expired += stepResult.Value;
        }

        return Result.Ok(expired);
    }

    private async Task<Result<int>> ExpireInTransactionAsync(
        ShareLink link,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var observedVersion = link.Version;
        var expireResult = link.Expire(now);
        if (expireResult.IsFailed)
        {
            return ShareLinkUseCaseSupport.TranslateDomainFailure<int>(expireResult.Errors);
        }

        if (link.Version == observedVersion)
        {
            return Result.Ok(0);
        }

        var writeResult = await Writer!.UpdateAsync(link, observedVersion, cancellationToken);
        if (writeResult.IsFailed)
        {
            return Result.Fail<int>(writeResult.Errors);
        }

        var eventResult = await Events!.AddAsync(ShareLinkEventKind.ShareLinkExpired, link.PublicId, cancellationToken);
        if (eventResult.IsFailed)
        {
            return Result.Fail<int>(eventResult.Errors);
        }

        var saveResult = await UnitOfWork!.SaveChangesAsync(cancellationToken);
        return saveResult.IsFailed ? Result.Fail<int>(saveResult.Errors) : Result.Ok(1);
    }

    private static bool HasCode(IError error, string code) =>
        error.Metadata.TryGetValue(CloudSharpError.ErrorCodeMetadataKey, out var value)
        && Equals(value, code);
}
