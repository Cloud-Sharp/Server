namespace CloudSharp.Benchmarks.Sql;

/// <summary>사용자가 고칠 수 있는 실패다. CLI는 스택 없이 메시지만 출력하고 종료 코드 1을 반환한다.</summary>
internal sealed class SqlBenchException(string message) : Exception(message);
