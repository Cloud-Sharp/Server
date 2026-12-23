using CloudSharp.Core.Abstractions.Observability;
using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.UseCases.FileAnalyses.Execution;
using FluentResults;

namespace CloudSharp.Core.UseCases.FileAnalyses;

/// <summary>
/// 업무 변경과 감사를 함께 커밋한다. 감사 등록·저장 실패와 커밋 결과 불명을 구분해 트랜잭션 밖에서 알린다.
/// 파일 버전이나 실행 순서의 경합으로 롤백된 시도는 경보하지 않는다.
/// </summary>
internal sealed class FileAnalysisAuditedTransaction(
    ITransactionExecutor transactionExecutor,
    IFileAnalysisAuditWriter auditWriter,
    IFileAnalysisAuditAlerts auditAlerts) : IFileAnalysisAuditWriter
{
    private Registration? _registration;

    internal async Task<Result<T>> ExecuteAsync<T>(
        Func<CancellationToken, Task<Result<T>>> operation,
        CancellationToken cancellationToken)
    {
        // 충돌 뒤 새 트랜잭션이 콜백에 진입하기 전에 실패해도 이전 감사로 경보하지 않는다.
        _registration = null;
        var operationSucceeded = false;
        Result<T> result;
        try
        {
            result = await transactionExecutor.ExecuteAsync(
                async ct =>
                {
                    // 실행 전략이 같은 콜백을 다시 부를 수 있다.
                    _registration = null;
                    operationSucceeded = false;
                    var outcome = await operation(ct);
                    operationSucceeded = outcome.IsSuccess;
                    return outcome;
                },
                cancellationToken: cancellationToken);
        }
        catch (Exception exception) when (_registration is not null && exception is not OperationCanceledException)
        {
            Alert(_registration, exception.GetType().Name, operationSucceeded);
            throw;
        }

        if (result.IsFailed && _registration is { } registration
            && (registration.Rejected || !IsWriteConflict(result.Errors)))
        {
            Alert(registration, Cause(result.Errors), operationSucceeded);
        }

        return result;
    }

    public Task<Result> RecordRetryAsync(
        FileAnalysisRetryAudit audit, CancellationToken cancellationToken = default) =>
        RecordAsync(
            new Registration(FileAnalysisAuditKind.Retry, audit.FilePublicId, audit.NewAnalysisPublicId),
            () => auditWriter.RecordRetryAsync(audit, cancellationToken));

    public Task<Result> RecordMalwareDetectionAsync(
        FileMalwareDetectionAudit audit, CancellationToken cancellationToken = default) =>
        RecordAsync(
            new Registration(FileAnalysisAuditKind.MalwareDetection, audit.FilePublicId, audit.AnalysisPublicId),
            () => auditWriter.RecordMalwareDetectionAsync(audit, cancellationToken));

    private async Task<Result> RecordAsync(Registration registration, Func<Task<Result>> record)
    {
        _registration = registration;
        var recorded = await record();
        if (recorded.IsFailed)
        {
            _registration = registration with { Rejected = true };
        }

        return recorded;
    }

    private void Alert(Registration registration, string cause, bool operationSucceeded)
    {
        // 콜백 성공 후 연결이 끊기면 DB는 이미 커밋했을 수 있다.
        if (operationSucceeded)
        {
            auditAlerts.CommitUnconfirmed(registration.Kind, registration.FilePublicId, registration.AnalysisPublicId, cause);
            return;
        }

        auditAlerts.Failed(registration.Kind, registration.FilePublicId, registration.AnalysisPublicId, cause);
    }

    private static bool IsWriteConflict(IReadOnlyCollection<IError> errors) =>
        FileAnalysisExecutionPolicy.HasCode(errors, ErrorCodes.Common.PreconditionFailed)
        || FileAnalysisExecutionPolicy.HasCode(errors, ErrorCodes.FileAnalysis.InvalidState);

    /// <summary>오류 메시지에는 저장값이 섞일 수 있어 코드나 형식 이름만 쓴다.</summary>
    private static string Cause(IReadOnlyList<IError> errors) =>
        errors.Select(error => error.Metadata.TryGetValue(CloudSharpError.ErrorCodeMetadataKey, out var code)
                ? code as string
                : null)
            .FirstOrDefault(code => !string.IsNullOrWhiteSpace(code))
        ?? errors[0].GetType().Name;

    private sealed record Registration(
        FileAnalysisAuditKind Kind,
        Guid FilePublicId,
        Guid AnalysisPublicId,
        bool Rejected = false);
}
