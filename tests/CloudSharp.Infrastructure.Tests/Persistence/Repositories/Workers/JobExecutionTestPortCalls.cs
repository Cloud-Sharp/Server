using System.Data;
using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Workers;
using FluentResults;
using Npgsql;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Workers;

/// <summary>포트 호출이 반환한 결과나 던진 예외를 그대로 담는다. 실행기 번역 전의 동작을 확인한다.</summary>
internal sealed record Captured<T>(Result<T>? Result, Exception? Exception)
{
    public Result<T> RequireSuccess()
    {
        Assert.That(Exception, Is.Null, Exception?.ToString());
        Assert.That(Result, Is.Not.Null, "The port call did not return a result.");
        Assert.That(Result!.IsSuccess, Is.True, Result.ToString());
        return Result;
    }

    public T Value()
    {
        var result = RequireSuccess();
        return result.Value;
    }

    public ResultBase RequireFailure()
    {
        Assert.That(Exception, Is.Null, Exception?.ToString());
        Assert.That(Result, Is.Not.Null, "The port call did not return a result.");
        Assert.That(Result!.IsFailed, Is.True, Result.ToString());
        return Result;
    }

    public void RequireErrorCode(string errorCode) =>
        FolderRepositoryAssertions.AssertErrorCode(RequireFailure(), errorCode);

    public TException RequireException<TException>(bool exact = true)
        where TException : Exception
    {
        Assert.That(Exception, Is.Not.Null,
            $"Expected {typeof(TException).Name} but the call returned {Result?.ToString() ?? "null"}.");
        if (exact)
        {
            Assert.That(Exception, Is.TypeOf<TException>(), Exception!.ToString());
        }
        else
        {
            Assert.That(Exception, Is.InstanceOf<TException>(), Exception!.ToString());
        }

        return (TException)Exception!;
    }

    public PostgresException RequirePostgresError(string sqlState)
    {
        Assert.That(Exception, Is.Not.Null,
            $"Expected PostgreSQL error {sqlState} but the call returned {Result?.ToString() ?? "null"}.");
        for (Exception? cause = Exception; cause is not null; cause = cause.InnerException)
        {
            if (cause is PostgresException postgres && postgres.SqlState == sqlState)
            {
                return postgres;
            }
        }

        Assert.Fail($"Expected PostgreSQL error {sqlState}, actual: {Exception}");
        return null!;
    }

    public string Describe() =>
        Exception is not null ? $"{Exception.GetType().Name}: {Exception.Message}" : Result?.ToString() ?? "null";
}

internal sealed record CapturedResult(Result? Result, Exception? Exception)
{
    public Result RequireSuccess()
    {
        Assert.That(Exception, Is.Null, Exception?.ToString());
        Assert.That(Result, Is.Not.Null, "The port call did not return a result.");
        Assert.That(Result!.IsSuccess, Is.True, Result.ToString());
        return Result;
    }

    public ResultBase RequireFailure()
    {
        Assert.That(Exception, Is.Null, Exception?.ToString());
        Assert.That(Result, Is.Not.Null, "The port call did not return a result.");
        Assert.That(Result!.IsFailed, Is.True, Result.ToString());
        return Result;
    }

    public void RequireErrorCode(string errorCode) =>
        FolderRepositoryAssertions.AssertErrorCode(RequireFailure(), errorCode);

    public TException RequireException<TException>(bool exact = true)
        where TException : Exception
    {
        Assert.That(Exception, Is.Not.Null,
            $"Expected {typeof(TException).Name} but the call returned {Result?.ToString() ?? "null"}.");
        if (exact)
        {
            Assert.That(Exception, Is.TypeOf<TException>(), Exception!.ToString());
        }
        else
        {
            Assert.That(Exception, Is.InstanceOf<TException>(), Exception!.ToString());
        }

        return (TException)Exception!;
    }

    public PostgresException RequirePostgresError(string sqlState)
    {
        Assert.That(Exception, Is.Not.Null,
            $"Expected PostgreSQL error {sqlState} but the call returned {Result?.ToString() ?? "null"}.");
        for (Exception? cause = Exception; cause is not null; cause = cause.InnerException)
        {
            if (cause is PostgresException postgres && postgres.SqlState == sqlState)
            {
                return postgres;
            }
        }

        Assert.Fail($"Expected PostgreSQL error {sqlState}, actual: {Exception}");
        return null!;
    }

    public string Describe() =>
        Exception is not null ? $"{Exception.GetType().Name}: {Exception.Message}" : Result?.ToString() ?? "null";
}

internal static class PortCall
{
    public static readonly Error IntentionalRollback = new("Intentional rollback for contract test.");

    public static Result Commit() => Result.Ok();

    public static Result Rollback() => Result.Fail(IntentionalRollback);

    public static async Task<Captured<T>> CaptureAsync<T>(
        Func<CancellationToken, Task<Result<T>>> call, CancellationToken cancellationToken = default)
    {
        try
        {
            return new Captured<T>(await call(cancellationToken), null);
        }
        catch (Exception exception)
        {
            return new Captured<T>(null, exception);
        }
    }

    public static async Task<CapturedResult> CaptureAsync(
        Func<CancellationToken, Task<Result>> call, CancellationToken cancellationToken = default)
    {
        try
        {
            return new CapturedResult(await call(cancellationToken), null);
        }
        catch (Exception exception)
        {
            return new CapturedResult(null, exception);
        }
    }

    public static async Task<Captured<T>> InTransactionAsync<T>(
        JobExecutionScope scope,
        Func<CancellationToken, Task<Result<T>>> call,
        JobExecutionRepositoryIntegrationTests.TransactionEnding ending = JobExecutionRepositoryIntegrationTests.TransactionEnding.Commit,
        CancellationToken cancellationToken = default)
    {
        Captured<T> captured = default!;
        await scope.Executor.ExecuteAsync(async token =>
        {
            captured = await CaptureAsync(call, token);
            if (ending == JobExecutionRepositoryIntegrationTests.TransactionEnding.Rollback)
            {
                return Rollback();
            }

            return captured.Result is { IsSuccess: true } ? Commit() : Rollback();
        }, IsolationLevel.ReadCommitted, cancellationToken);
        return captured;
    }

    public static async Task<CapturedResult> InTransactionAsync(
        JobExecutionScope scope,
        Func<CancellationToken, Task<Result>> call,
        JobExecutionRepositoryIntegrationTests.TransactionEnding ending = JobExecutionRepositoryIntegrationTests.TransactionEnding.Commit,
        CancellationToken cancellationToken = default)
    {
        CapturedResult captured = default!;
        await scope.Executor.ExecuteAsync(async token =>
        {
            captured = await CaptureAsync(call, token);
            if (ending == JobExecutionRepositoryIntegrationTests.TransactionEnding.Rollback)
            {
                return Rollback();
            }

            return captured.Result is { IsSuccess: true } ? Commit() : Rollback();
        }, IsolationLevel.ReadCommitted, cancellationToken);
        return captured;
    }
}
